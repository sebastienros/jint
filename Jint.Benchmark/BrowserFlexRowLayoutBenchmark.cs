using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Flex-row geometry on a Bootstrap-shaped page: 50 wrapping <c>.row</c>s of three or four <c>.col-md-*</c> cards and a
/// wrapping toolbar of nested rows at the top. A wrapping row's row count depends on its width, so any invalidation
/// drops the counts of every wrapping row and its ancestors, and the next read recounts them through their lines
/// (<c>Layout/box-model.md</c>, "A wrapping flex row is collected into lines"). These rows measure that, and the
/// retained-query read beside it. A wrapping row's count is dropped only by a change that reaches one of its couplings
/// (<c>FlatLayout.SizeQuery.WidthCouplings</c>): in a block <c>.container</c> a row has none, and inside a
/// <c>display: flex</c> app shell every row is coupled to the shell's items, so a class on the sidebar itself drops all
/// fifty while one on an element inside the sidebar, which is a block, drops none.
/// </summary>
/// <remarks>
/// <para>
/// Each row owns a page, warmed once with its own script and nothing else; engine construction and parsing are
/// excluded. Every row loops 100 passes inside one <c>Page.EvaluateAsync</c> and sums a value each pass depends on, so
/// the mailbox round trip is amortised (<c>Jint.Benchmark/AGENTS.md</c>). <c>RepeatedRectangles</c> is a cheap read
/// of retained boxes and needs the loop to rise above the round trip; <c>ToggleAndMeasure</c> recounts the page's
/// rows on every pass and is looped the same so the two read the same number of rectangles; <c>ToggleAndMeasureInShell</c>
/// is that loop on the same rows inside a flex shell, toggling a class on an element inside its sidebar, which reaches
/// no coupling, and <c>ToggleSidebarAndMeasure</c> toggles one on the sidebar itself, a shell item, which drops all fifty
/// counts for the next read to take back.
/// <c>ArithmeticControl</c> cannot reach layout, and is the cross-process floor.
/// </para>
/// <para>
/// No row clicks through the page's input path: no benchmark here has a pattern for one, and
/// <c>Page.ClickAsync</c> cannot be looped inside a script.
/// </para>
/// <para>
/// Self-contained, with no helper from the test projects, so that the same file builds against a base that predates it.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserFlexRowLayoutBenchmark
{
    private Browser.Browser _browser = null!;
    private Page _reads = null!;
    private Page _toggles = null!;
    private Page _shellToggles = null!;
    private Page _sidebarToggles = null!;
    private Page _control = null!;
    private string _html = null!;
    private string _shellHtml = null!;

    // An item deep in the page, in the 41st of the 50 rows: its rectangle needs every row above it.
    private const string Reads = """
        (() => { const target = document.getElementById('target'); let sum = 0;
          for (let i = 0; i < 100; i++) sum += target.getBoundingClientRect().top;
          return sum; })()
        """;

    // A class toggle on a header element no layout rule reads, then a read below every row.
    private const string Toggles = """
        (() => { const status = document.getElementById('status'), end = document.getElementById('end'); let sum = 0;
          for (let i = 0; i < 100; i++) {
            status.className = i & 1 ? 'on' : 'off'; sum += end.getBoundingClientRect().top;
          } return sum; })()
        """;

    // The same, with the toggled element inside the sidebar of the flex shell around the rows: the sidebar is a block,
    // whose hypothetical width follows from its own style alone, so the change reaches none of the rows' couplings.
    private const string ShellToggles = """
        (() => { const status = document.getElementById('nav-status'), end = document.getElementById('end'); let sum = 0;
          for (let i = 0; i < 100; i++) {
            status.className = i & 1 ? 'on' : 'off'; sum += end.getBoundingClientRect().top;
          } return sum; })()
        """;

    // A class no layout rule reads, on the sidebar itself: a change to a shell item's own style, which can move every
    // row's width, so it drops all fifty counts, and the read takes each back once the shell's lines are unchanged.
    private const string SidebarToggles = """
        (() => { const nav = document.getElementById('nav'), end = document.getElementById('end'); let sum = 0;
          for (let i = 0; i < 100; i++) {
            nav.className = i & 1 ? 'on' : 'off'; sum += end.getBoundingClientRect().top;
          } return sum; })()
        """;

    private const string Arithmetic = """
        (() => { let sum = 0; for (let i = 0; i < 10000; i++) sum += i; return sum; })()
        """;

    private const string Style = """
        <style>
        * { box-sizing: border-box }
        body { margin: 0 }
        .container { max-width: 1140px; padding: 0 12px }
        .row { display: flex; flex-wrap: wrap; margin: 0 -12px }
        .row > * { flex-shrink: 0; width: 100%; max-width: 100%; padding: 0 12px }
        .col-md-3 { flex: 0 0 auto; width: 25% }
        .col-md-4 { flex: 0 0 auto; width: 33.33333333% }
        .card { display: flex; flex-direction: column; border: 1px solid #ddd }
        .card-body { padding: 16px }
        .toolbar { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; padding: 8px }
        .group { display: flex; gap: 4px }
        .spacer { flex: 1 }
        .btn { padding: 4px 8px; min-width: 2.5rem }
        .on { color: green } .off { color: gray }
        </style>
        """;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser();
        var rows = string.Concat(Enumerable.Range(0, 50).Select(Row));
        _html = Style + "<header><span id='status' class='off'>status</span>" + Toolbar() + "</header><main class='container'>"
            + rows + "</main><footer><button id='end' class='btn'>End</button></footer>";
        _shellHtml = Style + "<header>" + Toolbar() + "</header><div style='display:flex'>"
            + "<nav id='nav' class='off' style='flex:0 0 200px'><span id='nav-status' class='off'>status</span><a href='#a'>Overview</a><a href='#b'>Documents</a></nav>"
            + "<main class='container' style='flex:1'>" + rows + "</main></div><footer><button id='end' class='btn'>End</button></footer>";
        _reads = await Create(_html, Reads);
        _toggles = await Create(_html, Toggles);
        _shellToggles = await Create(_shellHtml, ShellToggles);
        _sidebarToggles = await Create(_shellHtml, SidebarToggles);
        _control = await Create(_html, Arithmetic);
    }

    private static string Toolbar()
        => "<div class='toolbar'>"
            + "<div class='group'><button class='btn'>Tree</button><button class='btn'>Raw</button></div>"
            + "<div class='group'><button class='btn'>Expand all</button><button class='btn'>Collapse all</button></div>"
            + "<div class='group'><button class='btn'>-</button><span class='btn'>depth 2</span><button class='btn'>+</button></div>"
            + "<div class='spacer'></div>"
            + "<div class='group'><button class='btn'>Copy</button><a class='btn' href='#download'>Download</a></div>"
            + "</div>";

    private static string Row(int row)
    {
        var columns = row % 2 == 0 ? 3 : 4;
        var size = columns == 3 ? "col-md-4" : "col-md-3";
        return "<div class='row'>" + string.Concat(Enumerable.Range(0, columns).Select(column =>
            $"<div class='{size}'><div class='card'><div class='card-body'><h5>Card {row}.{column}</h5><p>Some text</p>"
            + $"<button class='btn'{(row == 40 && column == 1 ? " id='target'" : "")}>Open</button></div></div></div>")) + "</div>";
    }

    private async Task<Page> Create(string html, string script)
    {
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync(html);
        await page.EvaluateAsync(script);
        return page;
    }

    [Benchmark]
    public Task<double> RepeatedRectangles() => _reads.EvaluateAsync<double>(Reads);

    [Benchmark]
    public Task<double> ToggleAndMeasure() => _toggles.EvaluateAsync<double>(Toggles);

    [Benchmark]
    public Task<double> ToggleAndMeasureInShell() => _shellToggles.EvaluateAsync<double>(ShellToggles);

    [Benchmark]
    public Task<double> ToggleSidebarAndMeasure() => _sidebarToggles.EvaluateAsync<double>(SidebarToggles);

    [Benchmark]
    public Task<double> ArithmeticControl() => _control.EvaluateAsync<double>(Arithmetic);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
