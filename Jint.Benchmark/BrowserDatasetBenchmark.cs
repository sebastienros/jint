using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Benchmarks repeated <c>HTMLElement.dataset</c> (<c>DOMStringMap</c>) property reads — both single-word
/// lowercase (<c>el.dataset.plain</c>) and hyphenated camelCase (<c>el.dataset.userId</c>) — against a direct
/// <c>el.getAttribute('data-user-id')</c> control row and a plain JavaScript object property floor.
/// </summary>
/// <remarks>
/// <para>
/// <b>What each row is.</b> <see cref="DatasetLowercase"/> and <see cref="DatasetCamelCase"/> are the
/// subjects: <c>DomRealm.WrapDataset</c> caches the <c>DomNamedMapObject</c> directly on its
/// <c>DomStringMapAdapter</c> via a static factory delegate, and <c>DomStringMapAdapter.this[string]</c>
/// matches <c>data-*</c> attributes over <c>ReadOnlySpan&lt;char&gt;</c> (with stack-allocated hyphenation for
/// camelCase keys) instead of allocating a <c>"data-" + …</c> string on every read.
/// <see cref="GetAttributeControl"/> is the DOM control row on the same element shape, going through
/// <c>Element.getAttribute</c> directly so changes to <c>DomStringMapAdapter</c> cannot move it.
/// <see cref="PlainPropertyFloor"/> is the plain-object floor row.
/// </para>
/// <para>
/// <b>Pass counts.</b> Per <c>Jint.Benchmark/AGENTS.md</c>, every row loops inside script to amortise
/// <c>Page.EvaluateAsync</c>'s ~60–70 µs mailbox round trip. <see cref="DomDatasetPasses"/> (50,000) puts all
/// three DOM rows comfortably into the multi-millisecond range; <see cref="PlainPropertyPasses"/> (2,000,000)
/// scales the single-digit-nanosecond plain property read into the same window.
/// </para>
/// <para>
/// <b>Engine isolation.</b> One <see cref="Page"/> per row, built in <c>[GlobalSetup]</c> and warmed only with
/// that row's own script. Page construction and HTML parsing stay outside the measurement.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserDatasetBenchmark
{
    /// <summary>
    /// 50,000 reads per invocation put each DOM row in the multi-millisecond range, well above the ~60–70 µs
    /// <c>Page.EvaluateAsync</c> mailbox round trip.
    /// </summary>
    private const int DomDatasetPasses = 50_000;

    /// <summary>
    /// A plain JS property read is roughly 40× cheaper than a host DOM binding read, so 2,000,000 passes give
    /// <see cref="PlainPropertyFloor"/> the same margin above the mailbox round trip.
    /// </summary>
    private const int PlainPropertyPasses = 2_000_000;

    private const string Document =
        "<!doctype html><html><body><div id=\"el\" class=\"card\" data-plain=\"alpha\" data-user-id=\"42195\" data-role=\"member\"></div></body></html>";

    private static readonly string DatasetLowercaseScript = ReadStringLength("el.dataset.plain", DomDatasetPasses);
    private static readonly string DatasetCamelCaseScript = ReadStringLength("el.dataset.userId", DomDatasetPasses);
    private static readonly string GetAttributeControlScript = ReadStringLength("el.getAttribute('data-user-id')", DomDatasetPasses);
    private static readonly string PlainPropertyFloorScript = ReadStringLength("obj.userId", PlainPropertyPasses);

    private Browser.Browser _browser = null!;
    private Page _datasetLowercase = null!;
    private Page _datasetCamelCase = null!;
    private Page _getAttributeControl = null!;
    private Page _plainPropertyFloor = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser();

        _datasetLowercase = await CreatePageAsync(DatasetLowercaseScript);
        _datasetCamelCase = await CreatePageAsync(DatasetCamelCaseScript);
        _getAttributeControl = await CreatePageAsync(GetAttributeControlScript);
        _plainPropertyFloor = await CreatePageAsync(PlainPropertyFloorScript, bindPlainObject: true);
    }

    private async Task<Page> CreatePageAsync(string script, bool bindPlainObject = false)
    {
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync(Document);
        await page.EvaluateAsync<double>("var el = document.getElementById('el'); 0;");
        if (bindPlainObject)
        {
            await page.EvaluateAsync<double>("var obj = { userId: '42195' }; 0;");
        }

        await page.EvaluateAsync<double>(script);
        return page;
    }

    private static string ReadStringLength(string expression, int passes) => $$"""
        (function () {
            var total = 0;
            for (var i = 0; i < {{passes}}; i++) {
                total += {{expression}}.length;
            }
            return total;
        })()
        """;

    [Benchmark]
    public Task<double> DatasetLowercase() => _datasetLowercase.EvaluateAsync<double>(DatasetLowercaseScript);

    [Benchmark]
    public Task<double> DatasetCamelCase() => _datasetCamelCase.EvaluateAsync<double>(DatasetCamelCaseScript);

    [Benchmark]
    public Task<double> GetAttributeControl() => _getAttributeControl.EvaluateAsync<double>(GetAttributeControlScript);

    [Benchmark(Baseline = true)]
    public Task<double> PlainPropertyFloor() => _plainPropertyFloor.EvaluateAsync<double>(PlainPropertyFloorScript);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
