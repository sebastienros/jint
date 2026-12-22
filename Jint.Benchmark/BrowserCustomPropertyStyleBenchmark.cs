using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Custom property reads on a page without flex rows: <c>getComputedStyle(h3).color</c> for the 700 cards of
/// <see cref="BrowserStyleSelectorPatternsBenchmark"/>'s document, styled with design tokens or without them.
/// </summary>
/// <remarks>
/// <para>
/// <b>What each row is.</b>
/// </para>
/// <list type="bullet">
/// <item><description>
/// <see cref="TokenColor"/> — <c>:root { --fg: …; --gap: … }</c> and <c>color: var(--fg); padding: var(--gap)</c> on the
/// cards' titles and descriptions. Each read substitutes <c>--fg</c>, which each title inherits through its link, card,
/// list item, list, main, body and root: the cascade answers a custom property from the rules that declare one while an
/// element has no full state, so the walk up matches only those rules against each ancestor.
/// </description></item>
/// <item><description>
/// <see cref="PlainColor"/> — the same rules with the tokens' values written out: the same reads with no custom property,
/// the floor this change cannot reach.
/// </description></item>
/// </list>
/// <para>
/// <b>Engine isolation.</b> One <see cref="Page"/> per row, built in <c>[GlobalSetup]</c> and warmed with that row's own
/// script. Each call first toggles an attribute on <c>&lt;body&gt;</c>, so the cascade is computed afresh rather than read
/// back from the previous call's traversal, and reads all 700 titles, well above the mailbox round trip.
/// </para>
/// <para>
/// Self-contained, so that the same file builds against a base that predates it.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserCustomPropertyStyleBenchmark
{
    private const string ReadScript = """
        (function () {
            document.body.toggleAttribute('data-pass');
            var titles = document.getElementsByTagName('h3'), n = 0;
            for (var i = 0; i < titles.length; i++) n += getComputedStyle(titles[i]).color.length;
            return n;
        })()
        """;

    private Browser.Browser _browser = null!;
    private Page _tokens = null!;
    private Page _plain = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser(new BrowserOptions { MaxTaskDuration = TimeSpan.FromMinutes(5) });
        _tokens = await CreatePageAsync(":root { --fg: rgb(1, 2, 3); --muted: rgb(4, 5, 6); --gap: 4px } "
            + ".card h3 { color: var(--fg); padding: var(--gap) } .card p { color: var(--muted); padding: var(--gap) }");
        _plain = await CreatePageAsync(".card h3 { color: rgb(1, 2, 3); padding: 4px } .card p { color: rgb(4, 5, 6); padding: 4px }");
    }

    private async Task<Page> CreatePageAsync(string css)
    {
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync(Document(css));
        await page.EvaluateAsync<double>(ReadScript);
        return page;
    }

    private static string Document(string css)
    {
        var html = new StringBuilder("<!doctype html><html lang=en><title>styles</title><style>").Append(css)
            .Append("</style><body><main><h1>Resources</h1><ul id=list>");
        for (var i = 0; i < 700; i++)
        {
            html.Append("<li><article class=card><a href=\"/r/").Append(i).Append("/\"><img src=\"data:image/gif;base64,R0lGODlhAQABAAAAACw=\" alt=\"Resource ")
                .Append(i).Append("\" width=40 height=40><h3>Resource ").Append(i).Append("</h3></a><p>Description of resource ").Append(i)
                .Append(", with <strong>emphasis</strong> and <code>code</code>.</p><ul><li><span>tag</span></li><li><span>tag</span></li></ul>")
                .Append("<label><input type=checkbox> Pick ").Append(i).Append("</label></article></li>");
        }

        return html.Append("</ul></main></body>").ToString();
    }

    [Benchmark]
    public Task<double> TokenColor() => _tokens.EvaluateAsync<double>(ReadScript);

    [Benchmark(Baseline = true)]
    public Task<double> PlainColor() => _plain.EvaluateAsync<double>(ReadScript);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
