#nullable enable

using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Script-driven <c>appendChild</c> / <c>insertBefore</c> / <c>removeChild</c> inside one script, which is what
/// <c>DomFailures.PrepareMutation</c> and the mutation notifications it arranges sit on.
/// </summary>
/// <remarks>
/// Each row creates its own page/engine and warms only its workload; construction is excluded. One batch is
/// 500 iterations of two <c>createElement</c>s and four mutators (two inserts, two removals), 2,000 mutations,
/// run inside a single script so the page mailbox is amortised. Results are per batch, with a checked result.
/// <list type="bullet">
/// <item><c>NoRegistry</c>: the page never mentions <c>customElements</c>, so no registry exists. The control.</item>
/// <item><c>UndefinedRegistry</c>: the registry exists (a script read <c>customElements</c>) and nothing is
/// defined, which is what a framework feature-detecting custom elements leaves behind. It must cost what
/// <c>NoRegistry</c> costs.</item>
/// <item><c>DefinedPlainElements</c>: a definition exists, but the loop mutates ordinary elements. The
/// registry watches the document, so this row prices that watch.</item>
/// <item><c>DefinedCustomElements</c>: the loop inserts and removes real custom elements with connected and
/// disconnected callbacks, 2,000 callbacks per batch (the checked result).</item>
/// </list>
/// Only public Browser/Page APIs are used.
/// </remarks>
[MemoryDiagnoser]
public class BrowserMutationWatchBenchmark
{
    private const int Iterations = 500;

    private Browser.Browser _browser = null!;
    private Page _page = null!;
    private string _script = null!;
    private double _expected;

    [GlobalSetup(Target = nameof(NoRegistry))]
    public Task SetupNoRegistry() => Setup("", "div", expected: 0);

    [GlobalSetup(Target = nameof(UndefinedRegistry))]
    public Task SetupUndefinedRegistry() => Setup("void customElements.get('x-warm');", "div", expected: 0);

    [GlobalSetup(Target = nameof(DefinedPlainElements))]
    public Task SetupDefinedPlainElements()
        => Setup("customElements.define('x-bench-unused', class extends HTMLElement {});", "div", expected: 0);

    [GlobalSetup(Target = nameof(DefinedCustomElements))]
    public Task SetupDefinedCustomElements() => Setup("""
        customElements.define('x-bench', class extends HTMLElement {
          connectedCallback() { calls++; }
          disconnectedCallback() { calls++; }
        });
        """, "x-bench", expected: 4 * Iterations);

    private async Task Setup(string prelude, string tag, double expected)
    {
        _browser = new Browser.Browser(new BrowserOptions { MaxTaskDuration = TimeSpan.FromSeconds(30) });
        _page = await _browser.NewPageAsync();
        await _page.SetContentAsync("<!doctype html><body><div id=\"host\"></div></body>");
        await _page.EvaluateAsync("var calls = 0, host = document.getElementById('host');" + prelude);
        _script = "(()=>{calls=0;for(let i=0;i<" + Iterations + ";i++){"
            + "const a=document.createElement('" + tag + "'),b=document.createElement('" + tag + "');"
            + "host.appendChild(a);host.insertBefore(b,a);host.removeChild(a);host.removeChild(b);}"
            + "return host.childNodes.length+calls;})()";
        _expected = expected;
        await Run();
        if (_page.Errors.Count != 0) throw new InvalidOperationException("Mutation-watch benchmark setup failed.");
    }

    private async Task<double> Run()
    {
        var result = await _page.EvaluateAsync<double>(_script);
        if (result != _expected) throw new InvalidOperationException("Mutation-watch benchmark lost a mutation or a callback.");
        return result;
    }

    [Benchmark] public Task<double> NoRegistry() => Run();
    [Benchmark] public Task<double> UndefinedRegistry() => Run();
    [Benchmark] public Task<double> DefinedPlainElements() => Run();
    [Benchmark] public Task<double> DefinedCustomElements() => Run();

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();
}
