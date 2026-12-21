using Jint.Browser.Dom.Views;
using Jint.Browser.Runtime;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// The computed-style traversal is reused across a mutation scope that changed nothing the style can observe, and is
/// still retired by every change that can. <c>traversalStamp()</c> counts the distinct traversals
/// <c>getComputedStyle</c> would have read, so a reuse is an unchanged number rather than a timing.
/// </summary>
/// <remarks>
/// Every generated mutator opens a layout mutation scope, so <c>document.createElement</c> and its siblings used to
/// retire every computed style of the document although they leave the tree, the sheets and the page state alone. The
/// traversal's witness no longer reads the layout version: what a style can observe has a witness of its own
/// (<see cref="StyleInvalidationTests"/> pins each of them), and the scope's own revision only advances where it must.
/// </remarks>
public sealed class StyleReuseTests
{
    private const string Markup = """
        <style>#target { color: rgb(0, 0, 255) } #target.on { color: rgb(255, 0, 0) } #flag:checked ~ #target { color: rgb(0, 128, 0) }</style>
        <input id="name"><input type="checkbox" id="flag"><button id="target">Save</button><select id="pick"><option>a</option><option selected>b</option></select>
        """;

    private const string Blue = "rgb(0, 0, 255)";

    // Each of these opens a mutation scope, runs and leaves the document stamp, the sheets, the page's pointer and
    // focus state a rule can name, and every witness the query reads exactly as they were.
    [TestCase("document.createElement('div')")]
    [TestCase("document.createElementNS('http://www.w3.org/1999/xhtml', 'div')")]
    [TestCase("document.createTextNode('x')")]
    [TestCase("document.createComment('x')")]
    [TestCase("document.createDocumentFragment()")]
    [TestCase("detached.innerHTML = ''")]
    [TestCase("document.getElementById('name').focus()")]
    [TestCase("document.getElementById('name').select()")]
    [TestCase("document.getElementById('name').blur()")]
    [TestCase("document.cookie = 'a=b'")]
    [TestCase("target.removeAttribute('data-absent')")]
    public async Task AScopeThatChangesNothingTheStyleCanObserveKeepsTheTraversal(string noop)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<string>($$"""
            (() => {
              const target = document.getElementById('target'), detached = document.createElement('div');
              const color = () => getComputedStyle(target).color;
              const first = color(), stamp = traversalStamp(), domStamp = documentStamp();
              {{noop}};
              const second = color();
              return [first, second, stamp === traversalStamp(), domStamp === documentStamp()].join('|');
            })()
            """)).Should().Be($"{Blue}|{Blue}|true|true", noop);
        page.Errors.Should().BeEmpty();
    }

    // The same scopes in a run of reads: one traversal answers all of them, where it was one per scope.
    [Test]
    public async Task ManyEmptyScopesBetweenReadsBuildOneTraversal()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              let sum = 0;
              for (let i = 0; i < 50; i++) {
                document.createElement('div');
                document.createTextNode('x');
                document.createComment('x');
                sum += getComputedStyle(target).color.length;
                traversalStamp();
              }
              return [sum, traversalStamp()].join('|');
            })()
            """)).Should().Be($"{50 * Blue.Length}|1");
        page.Errors.Should().BeEmpty();
    }

    // The control: each of these changes something a style can observe, so the traversal must be rebuilt.
    [TestCase("target.className = 'on'", "rgb(255, 0, 0)")]
    [TestCase("target.setAttribute('data-x', '1')", Blue)]
    [TestCase("target.textContent = 'Saved'", Blue)]
    [TestCase("document.body.appendChild(detached)", Blue)]
    [TestCase("detached.innerHTML = 'x'; document.body.appendChild(detached)", Blue)]
    [TestCase("target.style.color = 'rgb(1, 2, 3)'", "rgb(1, 2, 3)")]
    [TestCase("document.getElementById('flag').checked = true", "rgb(0, 128, 0)")]
    [TestCase("document.getElementById('pick').value = 'a'", Blue)]
    [TestCase("document.getElementById('name').value = 'typed'", Blue)]
    public async Task AChangeAStyleCanObserveRebuildsTheTraversal(string change, string expected)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<string>($$"""
            (() => {
              const target = document.getElementById('target'), detached = document.createElement('div');
              const color = () => getComputedStyle(target).color;
              const first = color(), stamp = traversalStamp();
              {{change}};
              const second = color();
              return [first, second, stamp === traversalStamp()].join('|');
            })()
            """)).Should().Be($"{Blue}|{expected}|false", change);
        page.Errors.Should().BeEmpty();
    }

    // A focus change is invisible to a document whose rules never name :focus, and not to one whose rules do.
    [TestCase("", true)]
    [TestCase("#name:focus { color: rgb(9, 9, 9) }", false)]
    [TestCase("#name:focus-within { color: rgb(9, 9, 9) }", false)]
    [TestCase("#name:focus-visible { color: rgb(9, 9, 9) }", false)]
    public async Task FocusRetiresTheTraversalOnlyWhenARuleNamesIt(string rule, bool reused)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<style>{rule}</style>" + Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<bool>("""
            (() => {
              getComputedStyle(document.getElementById('target')).color;
              const stamp = traversalStamp();
              document.getElementById('name').focus();
              getComputedStyle(document.getElementById('target')).color;
              return stamp === traversalStamp();
            })()
            """)).Should().Be(reused);
        page.Errors.Should().BeEmpty();
    }

    // The scope's own revision still moves where a scope can write what no witness reads.
    [Test]
    public async Task AnUnclassifiedLoopCallbackRetiresTheTraversal()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<int>("(() => { getComputedStyle(document.getElementById('target')).color; return traversalStamp(); })()"))
            .Should().Be(1);
        await page.RunOnLoopAsync(_ => 0);
        (await page.EvaluateAsync<int>("(() => { getComputedStyle(document.getElementById('target')).color; return traversalStamp(); })()"))
            .Should().Be(2, "RunOnLoopAsync can run any native writer, so it is an unknown scope");
    }

    // A style a callback reads while a scope is open may have been read mid-write: the scope's close retires it.
    [Test]
    public async Task ATraversalBuiltInsideAScopeIsRetiredWhenTheScopeCloses()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallTraversalCounter(page);

        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              // A getter that runs as an argument is converted inside the scope of the call it is passed to.
              let inside;
              document.createElement({ toString() { getComputedStyle(target).color; inside = traversalStamp(); return 'div'; } });
              getComputedStyle(target).color;
              return [inside, traversalStamp()].join('|');
            })()
            """)).Should().Be("1|2");
        page.Errors.Should().BeEmpty();
    }

    private static Task InstallTraversalCounter(global::Jint.Browser.Page page) => page.RunOnLoopAsync(engine =>
    {
        var runtime = PageRuntime.Find(engine)!;
        CssCascade.Traversal? previous = null;
        var count = 0;
        engine.SetValue("documentStamp", () => runtime.Document!.MutationStamp.ToString());
        engine.SetValue("traversalStamp", () =>
        {
            var current = CssCascade.Traversal.Current(runtime.Document!);
            if (!ReferenceEquals(previous, current))
            {
                previous = current;
                count++;
            }
            return count;
        });
        return 0;
    });
}
