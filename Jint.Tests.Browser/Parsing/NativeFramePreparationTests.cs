using System.Collections;
using System.Reflection;
using Jint.Browser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Constraints;
using Jint.HtmlParser;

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

    private static bool IsPreparing(object parser)
        => Pending(parser).Cast<object>().Any(pending => (bool) pending.GetType()
            .GetField("Preparing", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pending)!);

    private sealed class Probe : Constraint
    {
        internal Action? Checking;
        public override void Check() => Checking?.Invoke();
        public override void Reset() { }
    }
}
