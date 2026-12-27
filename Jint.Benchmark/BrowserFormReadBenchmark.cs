using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Reads of members that a form or a select inherits, in a loop. Both objects have own properties that the document
/// decides, <c>form.username</c> and <c>select[0]</c>, so the engine asks them for the name before it answers from the
/// prototype. For a form that question is about every control it owns (sebastienros/jint#5166).
/// </summary>
/// <remarks>
/// <para>
/// <b>What each row is.</b> <see cref="FormNodeType"/> and <see cref="FormElements"/> read an inherited accessor of a
/// form that has no control of that name. <see cref="FormAppend"/> calls an inherited method whose effect is a new
/// control, so that each read follows a change of the tree; an answer that is remembered only until the next mutation
/// is of no use to it. <see cref="FormAppendNamed"/> gives each of those controls a name that the page has not seen, also
/// not in an earlier run of the row, so that whatever the form remembers about its names has to grow with every append.
/// <see cref="SelectValue"/> does the same as the first two for a select. <see cref="DivNodeType"/>
/// is the control: the same accessor on an element without such properties, in the same document.
/// </para>
/// <para>
/// <b>The size of the page is a parameter</b> because it must not matter: the rows should read the same for both values.
/// <see cref="FormAppendNamed"/> may differ a little: the names of controls that left pile up, and the form collects its
/// names from the whole tree again once or twice in a run.
/// </para>
/// <para>
/// <b>Pass counts.</b> A <c>Page.EvaluateAsync</c> round trip costs about 60-70 µs, so every row repeats its work inside
/// the script. The reads cost between about 0.05 and one microsecond, which makes 20,000 of them one or more
/// milliseconds. An append costs several times as much, and <see cref="AppendPasses"/> also bounds how far the
/// document grows before the row takes its controls out again.
/// </para>
/// <para>
/// <b>Engine isolation.</b> One <see cref="Page"/> per row, built in <c>[GlobalSetup]</c> and warmed only with that row's
/// own script.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserFormReadBenchmark
{
    private const int ReadPasses = 20_000;
    private const int AppendPasses = 500;

    /// <summary>The number of elements in the page beside the form.</summary>
    [Params(200, 2_000)]
    public int Elements { get; set; }

    private static readonly string FormNodeTypeScript = Read("form.nodeType");
    private static readonly string FormElementsScript = Read("(form.elements ? 1 : 0)");
    private static readonly string SelectValueScript = Read("select.value.length");
    private static readonly string DivNodeTypeScript = Read("div.nodeType");

    private static readonly string FormAppendScript = Append("");
    private static readonly string FormAppendNamedScript = Append("input.name = 'added' + added++;");

    private Browser.Browser _browser = null!;
    private Page _formNodeType = null!;
    private Page _formElements = null!;
    private Page _formAppend = null!;
    private Page _formAppendNamed = null!;
    private Page _selectValue = null!;
    private Page _divNodeType = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser();

        _formNodeType = await CreatePageAsync(FormNodeTypeScript);
        _formElements = await CreatePageAsync(FormElementsScript);
        _formAppend = await CreatePageAsync(FormAppendScript);
        _formAppendNamed = await CreatePageAsync(FormAppendNamedScript);
        _selectValue = await CreatePageAsync(SelectValueScript);
        _divNodeType = await CreatePageAsync(DivNodeTypeScript);
    }

    private async Task<Page> CreatePageAsync(string script)
    {
        var page = await _browser.NewPageAsync();
        await page.SetContentAsync(Document(Elements));
        await page.EvaluateAsync<double>(
            "var form = document.getElementById('form'), select = document.getElementById('select'), div = document.getElementById('div'), added = 0; 0;");
        await page.EvaluateAsync<double>(script);
        return page;
    }

    /// <summary>A form with ten named controls after <paramref name="elements"/> other elements.</summary>
    private static string Document(int elements)
    {
        var html = new StringBuilder("<!doctype html><html><body><div id=\"div\">");

        for (var i = 0; i < elements; i++)
        {
            html.Append("<span class=\"cell\"></span>");
        }

        html.Append("</div><form id=\"form\"><select id=\"select\" name=\"country\"><option>FI</option><option>US</option></select>");

        for (var i = 0; i < 9; i++)
        {
            html.Append("<input id=\"field").Append(i).Append("\" name=\"name").Append(i).Append("\">");
        }

        return html.Append("</form></body></html>").ToString();
    }

    private static string Read(string expression) => $$"""
        (function () {
            var total = 0;
            for (var i = 0; i < {{ReadPasses}}; i++) {
                total += {{expression}};
            }
            return total;
        })()
        """;

    private static string Append(string prepare) => $$"""
        (function () {
            for (var i = 0; i < {{AppendPasses}}; i++) {
                var input = document.createElement('input');
                {{prepare}}
                form.appendChild(input);
            }
            var total = form.children.length;
            for (var i = 0; i < {{AppendPasses}}; i++) {
                form.removeChild(form.lastChild);
            }
            return total;
        })()
        """;

    [Benchmark]
    public Task<double> FormNodeType() => _formNodeType.EvaluateAsync<double>(FormNodeTypeScript);

    [Benchmark]
    public Task<double> FormElements() => _formElements.EvaluateAsync<double>(FormElementsScript);

    [Benchmark]
    public Task<double> FormAppend() => _formAppend.EvaluateAsync<double>(FormAppendScript);

    [Benchmark]
    public Task<double> FormAppendNamed() => _formAppendNamed.EvaluateAsync<double>(FormAppendNamedScript);

    [Benchmark]
    public Task<double> SelectValue() => _selectValue.EvaluateAsync<double>(SelectValueScript);

    [Benchmark(Baseline = true)]
    public Task<double> DivNodeType() => _divNodeType.EvaluateAsync<double>(DivNodeTypeScript);

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
