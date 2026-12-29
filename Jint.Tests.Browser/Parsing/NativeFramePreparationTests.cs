using System.Collections;
using System.Reflection;
using Jint.Browser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Browser.Runtime.Parsing;
using Jint.Constraints;
using Jint.HtmlParser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

public sealed class NativeFramePreparationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task APreparationFailureRetainsTheUnstartedFrameForHealthyRecovery(bool cancelled)
    {
        var probe = new Probe();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions().ConfigureEngine(options => options.AddConstraint(probe)));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body></body>");
        Exception original = cancelled ? new OperationCanceledException("frame preparation") : new TimeoutException("frame preparation");
        var retained = false;
        var failure = await Caught.ExceptionAsync(() => page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var parser = runtime.Parser!;
            var document = runtime.Document!;
            var frame = document.CreateElement("iframe");
            DomDocumentElements.Body(document)!.AppendChild(frame);
            probe.Checking = () =>
            {
                if (!IsPreparing(parser)) return;
                probe.Checking = null;
                throw original;
            };
            try { parser.RecoverNativeMutationNotifications(); }
            catch
            {
                Pending(parser).Cast<object>().Should().ContainSingle();
                DomBrowsingContext.OfFrame(frame).Should().BeNull();
                retained = true;
                throw;
            }
            return true;
        }));
        probe.Checking = null;
        failure.Should().BeSameAs(original);
        retained.Should().BeTrue();
        (await page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await page.EvaluateAsync<bool>("frames.length === 1 && frames[0].document.body !== null")).Should().BeTrue();
    }

    [Test]
    public async Task CancellationReturnedFromTheFinalPreparationCheckPrecedesNavigationCommit()
    {
        var probe = new Probe();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { MaxFrameDocuments = 2 }
            .ConfigureEngine(options => options.AddConstraint(probe)));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body></body>");
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var parser = runtime.Parser!;
            var document = runtime.Document!;
            var body = DomDocumentElements.Body(document)!;
            var warmupChecks = 0;
            probe.Checking = () => { if (IsPreparing(parser)) warmupChecks++; };
            body.AppendChild(document.CreateElement("iframe"));
            parser.RecoverNativeMutationNotifications();
            warmupChecks.Should().BeGreaterThan(0);
            var frame = document.CreateElement("iframe");
            body.AppendChild(frame);
            using var cancellation = new CancellationTokenSource();
            var constraint = engine.Constraints.Find<CancellationConstraint>()!;
            var originalToken = constraint.Token;
            constraint.Reset(cancellation.Token);
            var checks = 0;
            probe.Checking = () =>
            {
                if (!IsPreparing(parser) || ++checks != warmupChecks) return;
                probe.Checking = null;
                cancellation.Cancel(); // Return normally from the host check, rather than throw.
            };
            try
            {
                var failure = Assert.Throws<OperationCanceledException>(() => parser.RecoverNativeMutationNotifications());
                failure!.CancellationToken.Should().Be(cancellation.Token);
                checks.Should().Be(warmupChecks);
                Pending(parser).Cast<object>().Should().ContainSingle();
                DomBrowsingContext.OfFrame(frame).Should().BeNull();
            }
            finally { constraint.Reset(originalToken); probe.Checking = null; }
            parser.RecoverNativeMutationNotifications();
            DomBrowsingContext.OfFrame(frame)!.Active.Should().NotBeNull();
            return true;
        });
        (await page.EvaluateAsync<int>("frames.length")).Should().Be(2);
        page.Requests.Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }

    // A limit can stop the load of a frame at any of its checks, and the failure of a script does not stop the document around
    // it. What the load leaves of the frame must cause no failure of its own then, so every one of the checks is tried.
    [TestCase("<iframe srcdoc='<p title=a>b<script>1</script>'></iframe><p>after")]
    [TestCase("<body><script>document.body.append(document.createElement('iframe'))</script><p>after")]
    [TestCase("<body><script>const f = document.createElement('iframe'); f.srcdoc = '<p title=a>b'; document.body.append(f)</script><p>after")]
    [TestCase("<body><script>onload = () => { document.body.append(document.createElement('iframe')); }</script><p>after")]
    public async Task ALimitThatStopsTheLoadOfAFrameIsTheOnlyFailure(string html)
    {
        var probe = new Probe();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions().ConfigureEngine(options => options.AddConstraint(probe)));
        var page = await browser.NewPageAsync();
        var checks = 0;
        var stop = 0;
        probe.Checking = () =>
        {
            if (++checks == stop) throw new TimeoutException("stopped by the probe");
        };
        await page.SetContentAsync(html);
        var total = checks;
        total.Should().BeGreaterThan(0);

        var others = new HashSet<string>();
        for (var at = 1; at <= total; at++)
        {
            checks = 0;
            stop = at;
            var failure = await Caught.ExceptionAsync(() => page.SetContentAsync(html));
            stop = 0;
            if (failure is not null and not TimeoutException) others.Add(failure.ToString());
            foreach (var error in page.Errors)
            {
                if (error.Kind != PageErrorKind.BudgetExceeded) others.Add(error.Kind + ": " + error.Message);
            }
        }

        others.Should().BeEmpty();
    }

    // Each check stops the page once. Whatever that ends, every frame is asked for once and runs its script at most once, and
    // only the one that was loading at that moment can lack its script or its body.
    [TestCase("FRAMES")]
    [TestCase("<body><script>setTimeout(() => document.body.insertAdjacentHTML('beforeend', `FRAMES`), 0)</script>")]
    [TestCase("<div><template shadowrootmode=open>FRAMES</template></div>")]
    [TestCase("<body><script>setTimeout(() => document.body.setHTMLUnsafe('<div><template shadowrootmode=open>' + `FRAMES</template></div>`), 0)</script>")]
    public async Task AStoppedTurnNeitherLosesNorRepeatsAFrame(string html)
    {
        var frames = "<iframe srcdoc='<script>top.heard.push(1)</script>'></iframe><iframe src=/b?RUN></iframe>";
        if (html.Contains("setTimeout", StringComparison.Ordinal)) frames = frames.Replace("</script>", "<\\/script>", StringComparison.Ordinal);
        int checks = 0, stop = 0, run = 0;
        var probe = new Probe();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<script>top.heard.push(2)</script>")
            .Map("/", _ => LoopbackResponse.Html("<script>globalThis.heard = []</script>" +
                html.Replace("FRAMES", frames, StringComparison.Ordinal).Replace("RUN", $"{run}", StringComparison.Ordinal))),
            configureBrowser: options => options.ConfigureEngine(engine => engine.AddConstraint(probe)));
        probe.Checking = () =>
        {
            if (++checks == stop) throw new TimeoutException("stopped by the probe");
        };
        (await LoadAsync()).Should().Be("2 frames, scripts 1,2, 2 bodies, 1 requests");
        var total = checks;

        var outcomes = new HashSet<string?>();
        for (var at = 1; at <= total; at++)
        {
            checks = 0;
            stop = at;
            run = at;
            outcomes.Add(await LoadAsync());
        }

        outcomes.Should().BeSubsetOf([
            null,
            "0 frames, scripts , 0 bodies, 0 requests",
            "1 frames, scripts , 0 bodies, 0 requests",
            "1 frames, scripts , 1 bodies, 0 requests",
            "1 frames, scripts 1, 0 bodies, 0 requests",
            "1 frames, scripts 1, 1 bodies, 0 requests",
            "2 frames, scripts 1, 1 bodies, 1 requests",
            "2 frames, scripts 1, 2 bodies, 1 requests",
            "2 frames, scripts 2, 1 bodies, 1 requests",
            "2 frames, scripts 2, 2 bodies, 1 requests",
            "2 frames, scripts 1,2, 1 bodies, 1 requests",
            "2 frames, scripts 1,2, 2 bodies, 1 requests",
        ]).And.HaveCountGreaterThan(5);

        async Task<string?> LoadAsync()
        {
            var failure = await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/")));
            // The page can load before its timer has run, and nothing is on its way then. The idle wait runs what is due, also when
            // the probe stops it. It does not wait for the document of a frame, which the loop behind it does.
            if (failure is null) (await fixture.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();
            // The turn of the page's own parser was stopped, and the page is gone with it.
            while (failure is null && !await fixture.Page.RunOnLoopAsync(static engine => HasLoaded(PageRuntime.Find(engine)!.Parser!))) await Task.Delay(1);
            stop = 0;
            return failure is not null ? null : await fixture.Page.EvaluateAsync<string?>("""
                (() => {
                    if (!globalThis.heard) return null; // The first script was stopped.
                    const roots = [document, ...[...document.querySelectorAll('div')].map(host => host.shadowRoot)];
                    const frames = roots.flatMap(root => root ? [...root.querySelectorAll('iframe')] : []);
                    return `${frames.length} frames, scripts ${heard.sort()}, ${frames.filter(f => f.contentDocument.body).length} bodies, `;
                })()
                """) is { } found
                ? found + fixture.Server.Received.Count(request => request.Path == "/b" && request.Query.TrimStart('?') == $"{run}") + " requests"
                : null;
        }
    }

    // The turn that inserts a frame can be stopped before the frame has started. A later one starts it and waits for its
    // document, which runs tasks. That has to come before the document of another frame and not between two steps of its
    // parser, where it has no body yet.
    [Test]
    public async Task ATaskAfterAStoppedTurnFindsTheBodyOfTheOtherFrame()
    {
        ResponseHold first = new(), late = new();
        bool armed = false, stopped = false;
        int checks = 0, stop = 0;
        var probe = new Probe();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/first", _ => LoopbackResponse.Html("<p>first").HeldBy(first))
            .Map("/late", _ =>
            {
                // The script that inserts the frame waits for it. A task can only run when a later turn does.
                if (!stopped) late.Release();
                return LoopbackResponse.Html("<p>late").HeldBy(late);
            })
            .MapHtml("/", """
                <script>
                    globalThis.states = new Set();
                    setTimeout(() => {
                        const timer = setInterval(() => {
                            const body = document.getElementById('a').contentDocument.body;
                            states.add(body ? 'body' : 'no body');
                            release();
                            if (document.readyState === 'complete') clearInterval(timer);
                        }, 0);
                        const added = document.createElement('iframe');
                        added.src = '/late';
                        arm();
                        document.body.append(added);
                        inserted();
                    }, 0);
                </script><iframe id=a src=/first></iframe>
                """),
            configureBrowser: options => options.ConfigureEngine(engine => engine.AddConstraint(probe)));
        fixture.Page.Observe(new ScriptFunctions(engine => engine
            .SetValue("release", () => late.Release())
            .SetValue("inserted", () => armed = false)
            .SetValue("arm", () =>
            {
                // The document has arrived before the turn is stopped, so the next one goes on with it.
                first.Release();
                SpinWait.SpinUntil(() => LoopbackPage.ArrivedFrames(PageRuntime.Find(engine)!) != 0, TestBudgets.WedgeCeiling).Should().BeTrue();
                // Set here, on the thread of the page: the document before this one can still run checks and timers when its load
                // has ended.
                late = new();
                checks = 0;
                stopped = false;
                armed = true;
            })));
        probe.Checking = () =>
        {
            if (!armed || ++checks != stop) return;
            armed = false;
            stopped = true;
            throw new TimeoutException("stopped by the probe");
        };

        var outcomes = new SortedSet<string>(StringComparer.Ordinal);
        do
        {
            first = new();
            stop++;
            await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(TestBudgets.WedgeCeiling);
            outcomes.Add((await fixture.Page.EvaluateAsync<string>(
                "[...states].join() + ': ' + [...document.querySelectorAll('iframe')].map(f => f.contentDocument.body?.textContent).join()"))!);
        } while (stopped);

        TestContext.Out.WriteLine(stop + " checks: " + string.Join(" / ", outcomes));
        // The turn was stopped before the frame was inserted, and while its document was shown.
        outcomes.Should().Contain(static outcome => outcome.EndsWith(": first", StringComparison.Ordinal))
            .And.Contain(static outcome => outcome.EndsWith(": first,", StringComparison.Ordinal))
            .And.Contain("body: first,late").And.NotContain(static outcome => outcome.Contains("no body", StringComparison.Ordinal));
    }

    // A page can insert frames for as long as it lives.
    [Test]
    public async Task AFrameThatHasLoadedLeavesTheQueue()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body></body>");
        await page.EvaluateAsync("""
            for (const url of ['', 'data:text/html,a', '']) {
                const added = document.createElement('iframe');
                if (url) added.src = url; else added.srcdoc = 'b';
                document.body.append(added);
                added.remove();
            }
            """);
        var left = await page.RunOnLoopAsync(static engine => LoopbackPage.ArrivedFrames(PageRuntime.Find(engine)!));
        left.Should().Be(0);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ReentrantRecoveryLeavesThePreparingFrontAndBothLaterNavigationsIntact()
    {
        var probe = new Probe();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { MaxFrameDocuments = 2 }
            .ConfigureEngine(options => options.AddConstraint(probe)));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body></body>");
        var reentered = false;
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var parser = runtime.Parser!;
            var document = runtime.Document!;
            var body = DomDocumentElements.Body(document)!;
            body.AppendChild(document.CreateElement("iframe"));
            body.AppendChild(document.CreateElement("iframe"));
            probe.Checking = () =>
            {
                if (!IsPreparing(parser)) return;
                probe.Checking = null;
                parser.RecoverNativeMutationNotifications();
                reentered = true;
            };
            parser.RecoverNativeMutationNotifications();
            return true;
        });
        reentered.Should().BeTrue();
        (await page.EvaluateAsync<bool>("frames.length === 2 && frames[0] !== frames[1] && frames[0].document.body !== null && frames[1].document.body !== null"))
            .Should().BeTrue();
        page.Requests.Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AdoptionDuringPreparationDoesNotCreateANavigableInAnInertDocument()
    {
        var probe = new Probe();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions().ConfigureEngine(options => options.AddConstraint(probe)));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body></body>");
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var parser = runtime.Parser!;
            var document = runtime.Document!;
            var frame = document.CreateElement("iframe");
            DomDocumentElements.Body(document)!.AppendChild(frame);
            var inert = new Document(DocumentKind.Html);
            var root = inert.CreateElement("html");
            inert.AppendChild(root);
            var adopted = false;
            probe.Checking = () =>
            {
                if (!IsPreparing(parser)) return;
                probe.Checking = null;
                inert.AdoptNode(frame);
                root.AppendChild(frame);
                adopted = true;
            };
            parser.RecoverNativeMutationNotifications();
            adopted.Should().BeTrue();
            frame.OwnerDocument.Should().BeSameAs(inert);
            DomBrowsingContext.OfFrame(frame).Should().BeNull();
            return true;
        });
        (await page.EvaluateAsync<int>("frames.length")).Should().Be(0);
        page.Requests.Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }

    // Observe the private preparation boundary without adding a production callback or host API.
    private static IEnumerable Pending(object parser)
        => (IEnumerable) parser.GetType().GetField("_pendingFrameDocuments", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(parser)!;

    // Neither a frame nor a resource event is on its way any more.
    private static bool HasLoaded(ParserDriver parser)
        => !parser.HasPendingNativeRecovery && parser.GetType()
            .GetField("_pendingResourceEvents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(parser) is 0;

    private static bool IsPreparing(object parser)
        => Pending(parser).Cast<object>().Any(pending => (bool) pending.GetType()
            .GetField("Preparing", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pending)!);

    private sealed class ScriptFunctions(Action<Engine> define) : IPageObserver
    {
        public void DocumentCreated(PageRuntime runtime, string loaderId) => define(runtime.Engine);
    }

    private sealed class Probe : Constraint
    {
        internal Action? Checking;
        public override void Check() => Checking?.Invoke();
        public override void Reset() { }
    }
}
