using System.Globalization;
using System.Runtime.InteropServices;
using Jint.Browser;
using Jint.Runtime;

namespace Jint.Tests.Browser.Runtime;

using Browser = global::Jint.Browser.Browser;

public sealed class PageStackTests
{
    // Two mutually recursive calls per level, with siblings and DOM writes on the way back out.
    // This is finite framework work, not unbounded recursion or a tail call.
    private const string Traversal = """
        var root = { child: null, sibling: null };
        for (var i = 0; i < 256; i++) {
            root = { child: root, sibling: null };
            root.child.sibling = { child: null, sibling: null };
        }
        var visited = 0;
        var target = document.getElementById('result');
        function commitMutationEffects(node) {
            recursivelyTraverseMutationEffects(node);
            target.textContent = String(++visited);
        }
        function recursivelyTraverseMutationEffects(parent) {
            var child = parent.child;
            while (child !== null) {
                commitMutationEffects(child);
                child = child.sibling;
            }
        }
        """;

    [TestCase("inline")]
    [TestCase("evaluate")]
    [TestCase("timer")]
    public async Task AFiniteDeepCommitTraversalCompletesOnTheProductionPageThread(string entry)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        var invocation = entry == "inline" ? "commitMutationEffects(root);" : "";
        await page.SetContentAsync("<p id='result'></p><script>" + Traversal + invocation + "</script>");

        if (entry == "evaluate")
        {
            await page.EvaluateAsync("commitMutationEffects(root)");
        }
        else if (entry == "timer")
        {
            await page.EvaluateAsync("setTimeout(() => commitMutationEffects(root), 0)");
            await page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        }

        (await page.EvaluateAsync<string>("target.textContent")).Should().Be("513");
        page.Errors.Should().BeEmpty();

        // Exercise a warmed engine too, without rebuilding the tree or borrowing the test runner's stack.
        await page.EvaluateAsync("visited = 0; commitMutationEffects(root)");
        (await page.EvaluateAsync<int>("visited")).Should().Be(513);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    [Platform("MacOsX", Reason = "pthread_get_stacksize_np measures the native reservation on macOS.")]
    public async Task TheProductionPageThreadHasMultiMegabyteNativeStackHeadroom()
    {
        await using var browser = new Browser();
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        var bytes = await page.RunOnLoopAsync(_ => (ulong) NativeStackSize(NativeThreadSelf()));
        TestContext.Progress.WriteLine($"Page thread native stack reservation: {bytes} bytes");
        bytes.Should().BeGreaterThanOrEqualTo(8UL * 1024 * 1024);

        await page.SetContentAsync("<title>replacement engine</title>");
        (await page.RunOnLoopAsync(_ => (ulong) NativeStackSize(NativeThreadSelf()))).Should().Be(bytes);
    }

    [Test]
    public async Task ExcessiveRecursionStillThrowsAndThePageRemainsUsable()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        (await page.RunOnLoopAsync(engine => engine.Options.Constraints.StackOverflowGuard)).Should().BeTrue();
        await page.EvaluateAsync("function runaway() { return 1 + runaway(); }");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var act = async () => await page.EvaluateAsync("runaway()");
            (await act.Should().ThrowAsync<JavaScriptException>())
                .WithMessage("Maximum call stack size exceeded");

            (await page.EvaluateAsync<bool>(
                """
                (() => {
                    try { runaway(); }
                    catch (e) { return e instanceof RangeError && e.message === 'Maximum call stack size exceeded'; }
                    return false;
                })()
                """)).Should().BeTrue();
            (await page.EvaluateAsync<int>("[1, 2, 3].reduce((sum, value) => sum + value, 0)")).Should().Be(6);
            page.Errors.Should().BeEmpty();
        }
    }

    [Test]
    public async Task AnExplicitRecursionLimitStillRejectsBeforeNativeStackExhaustion()
    {
        var options = new BrowserOptions();
        options.ConfigureEngine(o => o.Constraints.MaxRecursionDepth = 32);
        await using var browser = new Browser(options);
        var page = await browser.NewPageAsync();

        var act = async () => await page.EvaluateAsync(
            "function recurse(n) { return n === 0 ? 0 : 1 + recurse(n - 1); } recurse(256)");
        await act.Should().ThrowAsync<RecursionDepthOverflowException>();

        (await page.EvaluateAsync<int>("recurse(16)")).Should().Be(16);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    [NonParallelizable]
    public async Task SequentialPagesReuseBoundedPooledThreads()
    {
        await using var browser = new Browser();
        var observedThreadIds = new HashSet<int>();
        for (var iteration = 0; iteration < 32; iteration++)
        {
            var page = await browser.NewPageAsync();
            var threadId = await page.RunOnLoopAsync(_ => Environment.CurrentManagedThreadId);
            observedThreadIds.Add(threadId);
            (await page.EvaluateAsync<int>("1 + 1")).Should().Be(2);

            await page.CloseAsync();
            browser.Contexts.SelectMany(context => context.Pages).Should().BeEmpty();
        }

        // Sequential pages reuse pooled 8 MiB workers rather than spawning a fresh OS thread per page.
        observedThreadIds.Count.Should().BeLessThan(32);
    }

    [Test]
    [NonParallelizable]
    public async Task PooledPageThreadsIsolateCultureAndAsyncLocalState()
    {
        var ambient = new AsyncLocal<string?>();
        var originalCallerCulture = CultureInfo.CurrentCulture;
        var originalCallerUICulture = CultureInfo.CurrentUICulture;

        try
        {
            ambient.Value = "caller-ambient";
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");

            await using var browser = new Browser();

            // Page 1: must not inherit caller's AsyncLocal, and mutates thread-ambient state on its loop.
            var first = await browser.NewPageAsync();
            var (firstThreadId, firstAmbientBefore, mutatedCulture, mutatedUICulture) = await first.RunOnLoopAsync(_ =>
            {
                var before = ambient.Value;
                var targetCulture = Thread.CurrentThread.CurrentCulture.Name == "de-DE" ? "es-ES" : "de-DE";
                var targetUICulture = Thread.CurrentThread.CurrentUICulture.Name == "ja-JP" ? "ko-KR" : "ja-JP";
                ambient.Value = "page-1-leaked";
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(targetCulture);
                Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo(targetUICulture);
                return (Environment.CurrentManagedThreadId, before, targetCulture, targetUICulture);
            });
            firstAmbientBefore.Should().BeNull();
            await first.CloseAsync();

            // Page 2: must observe clean ambient state even when reusing the exact same pooled thread.
            var reusedSameThread = false;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var next = await browser.NewPageAsync();
                var (threadId, ambientAfter, cultureName, uiCultureName) = await next.RunOnLoopAsync(_ => (
                    Environment.CurrentManagedThreadId,
                    ambient.Value,
                    Thread.CurrentThread.CurrentCulture.Name,
                    Thread.CurrentThread.CurrentUICulture.Name));
                await next.CloseAsync();

                ambientAfter.Should().BeNull();
                cultureName.Should().NotBe(mutatedCulture);
                uiCultureName.Should().NotBe(mutatedUICulture);
                if (threadId == firstThreadId)
                {
                    reusedSameThread = true;
                    break;
                }
            }

            reusedSameThread.Should().BeTrue("sequential pages should reuse the parked pooled worker");
        }
        finally
        {
            ambient.Value = null;
            CultureInfo.CurrentCulture = originalCallerCulture;
            CultureInfo.CurrentUICulture = originalCallerUICulture;
        }
    }

    [DllImport("libSystem", EntryPoint = "pthread_self")]
    private static extern nint NativeThreadSelf();

    [DllImport("libSystem", EntryPoint = "pthread_get_stacksize_np")]
    private static extern nuint NativeStackSize(nint thread);
}
