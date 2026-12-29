using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// The load of a page with several <c>srcdoc</c> frames, through the public <see cref="Page.SetContentAsync"/>. No request
/// leaves the process. Each frame gets its first <c>about:blank</c> and then its own document, and with
/// <see cref="Scripts"/> each of them runs a script in its window. The engine of the page is new in every operation.
/// </summary>
[MemoryDiagnoser]
public class BrowserFrameLoadBenchmark
{
    private Browser.Browser _browser = null!;
    private Page _page = null!;
    private string _source = null!;

    [Params(1, 16)]
    public int Frames { get; set; }

    [Params(false, true)]
    public bool Scripts { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        var frame = "<iframe srcdoc=\"<p>text</p>" + (Scripts ? "<script>top.ran = (top.ran ?? 0) + 1</script>" : "") + "\"></iframe>";
        _source = "<!doctype html><body>" + string.Concat(Enumerable.Repeat(frame, Frames));
        _browser = new Browser.Browser(new BrowserOptions { MaxFrameDocuments = Frames });
        _page = await _browser.NewPageAsync();
        await _page.SetContentAsync(_source);
        var loaded = await _page.EvaluateAsync<int>("[...document.querySelectorAll('iframe')].filter(f => f.contentDocument.querySelector('p')).length");
        var ran = await _page.EvaluateAsync<int>("globalThis.ran ?? 0");
        if (loaded != Frames || ran != (Scripts ? Frames : 0))
        {
            throw new InvalidOperationException($"{loaded} of {Frames} frames loaded, {ran} scripts ran.");
        }
    }

    [Benchmark]
    public Task SetContent() => _page.SetContentAsync(_source);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
