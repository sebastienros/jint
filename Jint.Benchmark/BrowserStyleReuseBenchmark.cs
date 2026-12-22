#nullable enable

using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// The computed-style traversal across a mutation scope that changed nothing: <c>getComputedStyle(row).display</c> for
/// 300 rows, with one call that opens a scope and leaves every input a style can observe as it was between the reads.
/// </summary>
/// <remarks>
/// <para>
/// <b>What each row is.</b> Every generated mutator opens a layout mutation scope, and the traversal's witness once
/// read the layout version, so each of these calls retired every computed style of the document and each read
/// rebuilt a query and recomputed the row and its ancestors. The scope no longer retires the traversal; what a style
/// observes is witnessed by the traversal and its query.
/// </para>
/// <list type="bullet">
/// <item><description><see cref="CreateElementBetweenReads"/> — <c>document.createElement('div')</c> before each read.</description></item>
/// <item><description><see cref="CreateTextAndCommentBetweenReads"/> — <c>createTextNode</c> and <c>createComment</c>, the other
/// two factories a renderer calls for every node it builds.</description></item>
/// <item><description><see cref="FocusBetweenReads"/> — <c>focus()</c> and <c>blur()</c> on a button no rule names, so the
/// scope and the focus change both leave the style as it was.</description></item>
/// <item><description><see cref="AttributeBetweenReads"/> — the control: a real attribute write on an unrelated element before each
/// read. It moves the document's mutation stamp, so each read rebuilds the traversal before and after the change,
/// and it must not get faster.</description></item>
/// <item><description><see cref="ReadsOnly"/> — the floor: the same reads with nothing between them.</description></item>
/// </list>
/// <para>
/// <b>Engine isolation.</b> One <see cref="Browser.Browser"/> and <see cref="Page"/> per row, built by that row's
/// <c>[GlobalSetup(Target = …)]</c> and warmed with its own script. Each call begins by toggling an attribute on
/// <c>&lt;body&gt;</c>, so the cascade starts afresh rather than being read back from the previous call's traversal, and
/// then reads all 300 rows, well above the mailbox round trip. Every row checks its result (five characters of
/// <c>block</c> per row) in setup and on every call, so a row that stopped reading the cascade fails rather than
/// getting faster.
/// </para>
/// <para>
/// Self-contained, so that the same file builds against a base that predates the change.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserStyleReuseBenchmark
{
    private const int Rows = 300;

    private Browser.Browser _browser = null!;
    private Page _page = null!;
    private string _script = null!;

    [GlobalSetup(Target = nameof(CreateElementBetweenReads))]
    public Task SetupCreateElement() => Setup("document.createElement('div');");

    [GlobalSetup(Target = nameof(CreateTextAndCommentBetweenReads))]
    public Task SetupCreateTextAndComment() => Setup("document.createTextNode('x'); document.createComment('x');");

    [GlobalSetup(Target = nameof(FocusBetweenReads))]
    public Task SetupFocus() => Setup("(i & 1 ? button.blur() : button.focus());");

    [GlobalSetup(Target = nameof(AttributeBetweenReads))]
    public Task SetupAttribute() => Setup("scratch.setAttribute('data-n', i);");

    [GlobalSetup(Target = nameof(ReadsOnly))]
    public Task SetupReadsOnly() => Setup("");

    private async Task Setup(string between)
    {
        _browser = new Browser.Browser(new BrowserOptions { MaxTaskDuration = TimeSpan.FromMinutes(5) });
        _page = await _browser.NewPageAsync();
        await _page.SetContentAsync(Document());
        await _page.EvaluateAsync("window.rows = Array.from(document.querySelectorAll('.row'));"
            + "window.button = document.getElementById('button'); window.scratch = document.getElementById('scratch');");
        _script = "(function () {"
            + "document.body.toggleAttribute('data-pass');"
            + "var n = 0;"
            + "for (var i = 0; i < rows.length; i++) { " + between + " n += getComputedStyle(rows[i]).display.length; }"
            + "return n;"
            + "})()";
        await Run();
        await Run();
        if (_page.Errors.Count != 0) throw new InvalidOperationException("Style-reuse benchmark setup failed.");
    }

    private async Task<double> Run()
    {
        var result = await _page.EvaluateAsync<double>(_script);
        if (result != "block".Length * Rows) throw new InvalidOperationException("Style-reuse benchmark read the wrong cascade: " + result + ".");
        return result;
    }

    private static string Document()
    {
        var html = new StringBuilder("<!doctype html><html lang=en><title>styles</title>")
            .Append("<style>main, section, article { display: block } .row { display: block; color: rgb(1, 2, 3); padding: 4px }")
            .Append(" .row span { color: rgb(4, 5, 6) } article > .row:nth-child(odd) { background-color: rgb(7, 8, 9) }")
            .Append(" button { display: inline-block }</style>")
            .Append("<body><i id=scratch></i><button id=button>Save</button><main><section><article>");
        for (var i = 0; i < Rows; i++)
        {
            html.Append("<div class=row><span>Row ").Append(i).Append("</span></div>");
        }

        return html.Append("</article></section></main></body>").ToString();
    }

    [Benchmark] public Task<double> CreateElementBetweenReads() => Run();
    [Benchmark] public Task<double> CreateTextAndCommentBetweenReads() => Run();
    [Benchmark] public Task<double> FocusBetweenReads() => Run();
    [Benchmark] public Task<double> AttributeBetweenReads() => Run();
    [Benchmark] public Task<double> ReadsOnly() => Run();

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
