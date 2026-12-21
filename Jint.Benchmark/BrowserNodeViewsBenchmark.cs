using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// The per-node views a UI framework reads on almost every node it renders (<c>childNodes</c>,
/// <c>children</c>, <c>attributes</c>, <c>classList</c>), over a tree the script builds and walks itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it is about.</b> A node's views and their wrappers used to be kept in
/// <c>ConditionalWeakTable</c>s keyed on the node and on the view: a few table entries per touched node, each a
/// GC dependent handle that every collection scans, created and dropped on every render. They now live on the
/// node (and, for a page runtime, the wrappers on the views). The <b>Cold</b> rows build a tree of about four
/// thousand nodes, read one view of every element once, and drop the tree, so each operation pays the creation
/// of every view and wrapper and leaves them to the collector: the churn a render loop produces. The <b>Warm</b>
/// rows read the same views of a tree built in setup, so every read finds the view it already made: they say
/// whether the lookup got slower, which is what a page re-reading the same nodes pays.
/// </para>
/// <para>
/// <b>Controls.</b> <see cref="ColdLocalName"/> and <see cref="WarmLocalName"/> read <c>localName</c> of every
/// element instead of a view. They build, walk and wrap exactly as the view rows do and never reach a view, so
/// they cannot execute the change and are the baseline of their category.
/// </para>
/// <para>
/// <b>Isolation.</b> One <see cref="Page"/>, hence one engine and one document, per row, built in that row's own
/// <c>[GlobalSetup(Target = ...)]</c> and warmed with that row's own script only. A row's process therefore holds
/// no other row's page or tree, whose weak-table entries are what this benchmark measures, and its number never
/// depends on which sibling reached a lane first. The loops run inside the script, so what a call adds over them is one mailbox
/// round trip, the same in every row. The tree is detached: layout invalidation and mutation observers belong
/// to other rows. Each row checks its own checksum against the tree's shape before it is measured.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class BrowserNodeViewsBenchmark
{
    private const int Sections = 40;
    private const int RowsPerSection = 24;

    // Elements: the root, a section each, and per row a paragraph holding a text node and a span holding one.
    private const int Rows = Sections * RowsPerSection;

    /// <summary>Builds the tree and answers its root. It is the same script in every row.</summary>
    private static readonly string Builder = $$"""
        function buildTree() {
          const root = document.createElement('div');
          for (let s = 0; s < {{Sections}}; s++) {
            const section = document.createElement('section');
            section.className = 'block open';
            for (let i = 0; i < {{RowsPerSection}}; i++) {
              const row = document.createElement('p');
              row.className = 'row r' + (i % 4);
              row.setAttribute('data-i', i);
              row.appendChild(document.createTextNode('item ' + i));
              const cell = document.createElement('span');
              cell.appendChild(document.createTextNode('x'));
              row.appendChild(cell);
              section.appendChild(row);
            }
            root.appendChild(section);
          }
          return root;
        }
        0;
        """;

    // What each read answers over the tree above, summed over every element querySelectorAll('*') returns - the
    // root's descendants, not the root - so a row that stopped reaching its view (or reached the wrong node) fails
    // in its setup instead of reporting a fast number.
    private const int LocalNameChars = Sections * 7 + Rows * 1 + Rows * 4;                           // section, p, span
    private const int ChildNodes = Sections * RowsPerSection + Rows * 2 + Rows * 1;                  // sections, rows, cells
    private const int Children = Sections * RowsPerSection + Rows * 1;                               // a cell is an element, a text is not
    private const int Attributes = Sections * 1 + Rows * 2;                                          // class; class and data-i
    private const int Classes = Sections * 2 + Rows * 2;                                             // 'block open'; 'row rN'

    private const string ReadLocalName = "total += el.localName.length;";
    private const string ReadChildNodes = "total += el.childNodes.length;";
    private const string ReadChildren = "total += el.children.length;";
    private const string ReadAttributes = "total += el.attributes.length;";
    private const string ReadClassList = "total += el.classList.length;";
    private const string ReadAllViews =
        "total += el.childNodes.length + el.children.length + el.attributes.length + el.classList.length;";

    // One Browser, one page and one engine per row: each row's process builds only its own. A setup shared by
    // every row would leave each of them holding the other rows' pages and trees, and the weak-table entries
    // those trees carry are exactly what this benchmark measures, so a row's GC cost would depend on its siblings.
    private Browser.Browser _browser = null!;
    private Row _row = null!;

    [GlobalSetup(Target = nameof(ColdLocalName))]
    public Task SetupColdLocalName() => CreateRow(ReadLocalName, LocalNameChars, warm: false);

    [GlobalSetup(Target = nameof(ColdChildNodes))]
    public Task SetupColdChildNodes() => CreateRow(ReadChildNodes, ChildNodes, warm: false);

    [GlobalSetup(Target = nameof(ColdChildren))]
    public Task SetupColdChildren() => CreateRow(ReadChildren, Children, warm: false);

    [GlobalSetup(Target = nameof(ColdAttributes))]
    public Task SetupColdAttributes() => CreateRow(ReadAttributes, Attributes, warm: false);

    [GlobalSetup(Target = nameof(ColdClassList))]
    public Task SetupColdClassList() => CreateRow(ReadClassList, Classes, warm: false);

    [GlobalSetup(Target = nameof(ColdAllViews))]
    public Task SetupColdAllViews() => CreateRow(ReadAllViews, ChildNodes + Children + Attributes + Classes, warm: false);

    [GlobalSetup(Target = nameof(WarmLocalName))]
    public Task SetupWarmLocalName() => CreateRow(ReadLocalName, LocalNameChars, warm: true);

    [GlobalSetup(Target = nameof(WarmChildNodes))]
    public Task SetupWarmChildNodes() => CreateRow(ReadChildNodes, ChildNodes, warm: true);

    [GlobalSetup(Target = nameof(WarmAllViews))]
    public Task SetupWarmAllViews() => CreateRow(ReadAllViews, ChildNodes + Children + Attributes + Classes, warm: true);

    private async Task CreateRow(string read, int expected, bool warm)
    {
        _browser = new Browser.Browser();
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><body></body>");
        await page.EvaluateAsync<double>(Builder);

        string script;
        if (warm)
        {
            // The tree and its elements are made once; each operation re-reads views that already exist.
            await page.EvaluateAsync<double>("var elements = Array.from(buildTree().querySelectorAll('*')); 0;");
            script = $$"""
                (() => {
                  let total = 0;
                  for (let i = 0; i < elements.length; i++) { const el = elements[i]; {{read}} }
                  return total;
                })()
                """;
        }
        else
        {
            // A new tree per operation: every view and wrapper is created, then dropped with the tree.
            script = $$"""
                (() => {
                  let total = 0;
                  const all = buildTree().querySelectorAll('*');
                  for (let i = 0; i < all.length; i++) { const el = all[i]; {{read}} }
                  return total;
                })()
                """;
        }

        _row = new Row(page, script);
        if (await _row.Run() != expected)
        {
            throw new InvalidOperationException("The node-view fixture does not have the shape its checksum assumes.");
        }
    }

    private sealed class Row(Page page, string script)
    {
        internal Task<double> Run() => page.EvaluateAsync<double>(script);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdLocalName() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdChildNodes() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdChildren() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdAttributes() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdClassList() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Cold")]
    public Task<double> ColdAllViews() => _row.Run();

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Warm")]
    public Task<double> WarmLocalName() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Warm")]
    public Task<double> WarmChildNodes() => _row.Run();

    [Benchmark]
    [BenchmarkCategory("Warm")]
    public Task<double> WarmAllViews() => _row.Run();

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
