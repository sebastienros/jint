#nullable enable

using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// A read of a global that the window does not own, which asks the document for an element or a frame of that name:
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object.
/// </summary>
/// <remarks>
/// <para>
/// Each row reads one name in a loop on a page of its own, whose document has about 1,400 elements.
/// </para>
/// <list type="bullet">
/// <item><description>
/// <see cref="MissingWithoutFrames"/> — <c>typeof</c> of a name that nothing has, the feature test that most libraries
/// begin with, on a page without frames. 20,000 reads.
/// </description></item>
/// <item><description>
/// <see cref="MissingWithFrames"/> — the same reads on a page with eight frames, each with a name of its own.
/// </description></item>
/// <item><description>
/// <see cref="SharedFrameName"/> — a name that all eight frames have, which answers the window of the first one in tree
/// order. The frames are at the end of the document, so an implementation that walks the tree to find the first one passes
/// everything before it. The document does not change between the reads, so one that remembers the answer walks once.
/// 2,000 reads: enough for the second kind to outweigh the trip to the page, and few enough for the first.
/// </description></item>
/// <item><description>
/// <see cref="OwnedGlobal"/> — the control: the loop of the missing name over a global that the window owns, which never
/// gets as far as the document. A difference here is the error of the machine.
/// </description></item>
/// </list>
/// <para>
/// One <see cref="Page"/>, and so one engine and one document, for each row, warmed with the script of that row only. The
/// setup checks the answer of every read, so that a row cannot measure something else.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserWindowNameBenchmark
{
    private const int Reads = 20_000;
    private const int SharedReads = 2_000;
    private const int FrameCount = 8;

    private const string MissingScript = """
        (function () {
            var n = 0;
            for (var i = 0; i < 20000; i++) { if (typeof missingName === 'undefined') n++; }
            return n;
        })()
        """;

    private const string SharedScript = """
        (function () {
            var n = 0;
            for (var i = 0; i < 2000; i++) { if (typeof sharedName === 'object') n++; }
            return n;
        })()
        """;

    private const string OwnedScript = """
        (function () {
            var n = 0;
            for (var i = 0; i < 20000; i++) { if (typeof ownedName === 'number') n++; }
            return n;
        })()
        """;

    private Browser.Browser _browser = null!;
    private Page _withoutFrames = null!;
    private Page _withFrames = null!;
    private Page _shared = null!;
    private Page _owned = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser(new BrowserOptions { MaxTaskDuration = TimeSpan.FromMinutes(5) });
        _withoutFrames = await CreatePageAsync(static _ => null, "length === 0", MissingScript, Reads);
        _withFrames = await CreatePageAsync(static i => "frame" + i, "frame7 === frames[7]", MissingScript, Reads);
        _shared = await CreatePageAsync(static _ => "sharedName", "sharedName === frames[0]", SharedScript, SharedReads);
        _owned = await CreatePageAsync(static _ => null, "(globalThis.ownedName = 1) === ownedName", OwnedScript, Reads);
    }

    private async Task<Page> CreatePageAsync(Func<int, string?> frameName, string check, string script, int expected)
    {
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync(Document(frameName));
        if (!await page.EvaluateAsync<bool>(check)) throw new InvalidOperationException("The page is not the one to measure: " + check);
        var count = await page.EvaluateAsync<double>(script);
        if (count != expected) throw new InvalidOperationException($"{count} of {expected} reads gave the expected answer.");
        return page;
    }

    /// <summary>A hundred cards, and behind them the frames. Without a source they need no request.</summary>
    private static string Document(Func<int, string?> frameName)
    {
        var html = new StringBuilder("<!doctype html><html lang=en><title>names</title><main><ul id=list>");
        for (var i = 0; i < 100; i++)
        {
            html.Append("<li id=card").Append(i).Append("><article><a href=\"/r/").Append(i).Append("\"><h3>Resource ").Append(i)
                .Append("</h3></a><p>Description, with <strong>emphasis</strong> and <code>code</code>.</p>")
                .Append("<ul><li><span>tag</span></li><li><span>tag</span></li></ul>")
                .Append("<label><input type=checkbox> Pick</label></article></li>");
        }
        html.Append("</ul></main>");
        for (var i = 0; i < FrameCount; i++)
        {
            if (frameName(i) is { } name) html.Append("<iframe name=").Append(name).Append("></iframe>");
        }
        return html.ToString();
    }

    [Benchmark]
    public Task<double> MissingWithoutFrames() => _withoutFrames.EvaluateAsync<double>(MissingScript);

    [Benchmark]
    public Task<double> MissingWithFrames() => _withFrames.EvaluateAsync<double>(MissingScript);

    [Benchmark]
    public Task<double> SharedFrameName() => _shared.EvaluateAsync<double>(SharedScript);

    [Benchmark(Baseline = true)]
    public Task<double> OwnedGlobal() => _owned.EvaluateAsync<double>(OwnedScript);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
