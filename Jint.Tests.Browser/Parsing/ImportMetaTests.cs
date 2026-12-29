#nullable enable
using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

/// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#hostgetimportmetaproperties</summary>
public sealed class ImportMetaTests
{
    private const string Meta = "window.url = import.meta.url; window.meta = import.meta;";

    private static async Task<LoopbackPage> LoadedAsync(string html)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/js/meta.js", _ => LoopbackResponse.Script(Meta))
            .Map("/js/url.js", _ => LoopbackResponse.Script("export const url = import.meta.url; export const next = import.meta.resolve('./next.js');"))
            .Map("/moved.js", _ => LoopbackResponse.Redirect(302, "/js/entry.js"))
            .Map("/js/entry.js", _ => LoopbackResponse.Script("import { url } from './url.js'; window.imported = url; " + Meta))
            .Map("/worker.js", _ => LoopbackResponse.Redirect(302, "/js/worker.js"))
            .Map("/js/worker.js", _ => LoopbackResponse.Script(
                "import { url, next } from './url.js'; postMessage([import.meta.url, import.meta.resolve('./x.js'), url, next].join());"))
            .MapHtml("/", html));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    [TestCase("<script type=module>" + Meta + "</script>", "/")]
    [TestCase("<base href=/sub/><script type=module>" + Meta + "</script>", "/sub/")]
    [TestCase("<script type=module>" + Meta + "</script><base href=/sub/>", "/")]
    [TestCase("<script type=module>import { url } from './js/url.js'; window.url = url;</script><base href=/sub/>", "/js/url.js")]
    [TestCase("<script type=module src=js/meta.js></script><base href=/sub/>", "/js/meta.js")]
    [TestCase("<script>for (const set of [{ src: '/js/url.js' }, { text: '" + Meta + "' }]) document.head.append(Object.assign(document.createElement('script'), "
        + "{ type: 'module', async: false }, set)); document.head.append(Object.assign(document.createElement('base'), { href: '/sub/' }));</script>", "/")]
    [TestCase("<script type=module src=/js/meta.js?a=1#b></script>", "/js/meta.js?a=1#b")]
    [TestCase("<script type=module src=/moved.js></script>", "/js/entry.js")]
    [TestCase("<script type=module src=/moved.js#b></script>", "/js/entry.js#b")]
    [TestCase("<script type=module>import { url } from './js/url.js'; window.url = url;</script>", "/js/url.js")]
    [TestCase("<script>import('./js/url.js').then(m => { window.url = m.url; });</script>", "/js/url.js")]
    public async Task TheUrlIsTheBaseUrlOfTheModule(string html, string url)
    {
        await using var fixture = await LoadedAsync(html);

        (await fixture.Page.WaitForAsync("window.url", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("url")).Should().Be(fixture.Url(url));
        fixture.Page.Errors.Should().BeEmpty();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script</summary>
    [Test]
    public async Task AModuleThatWasRedirectedImportsFromTheUrlOfItsResponse()
    {
        await using var fixture = await LoadedAsync("<script type=module src=/moved.js></script>");

        (await fixture.Page.EvaluateAsync<string>("imported")).Should().Be(fixture.Url("/js/url.js"));
    }

    [Test]
    public async Task AFrameHasTheUrlOfItsOwnModule()
    {
        await using var fixture = await LoadedAsync(
            "<iframe srcdoc=\"<base href=/sub/><script type=module>" + Meta + "</script>\"></iframe>");

        (await fixture.Page.EvaluateAsync<string>("frames[0].url")).Should().Be(fixture.Url("/sub/"));
        (await fixture.Page.EvaluateAsync<string>("frames[0].meta.resolve('./a.js')")).Should().Be(fixture.Url("/sub/a.js"));
        (await fixture.Page.EvaluateAsync<bool>("frames[0].meta.resolve instanceof frames[0].Function")).Should().BeTrue();
    }

    [Test]
    public async Task AModuleWorkerHasTheUrlOfItsScript()
    {
        await using var fixture = await LoadedAsync(
            "<script>const w = new Worker('/worker.js', { type: 'module' }); w.onmessage = e => { window.said = e.data; };</script>");

        (await fixture.Page.WaitForAsync("window.said", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("said")).Should().Be(string.Join(',',
            fixture.Url("/js/worker.js"), fixture.Url("/js/x.js"), fixture.Url("/js/url.js"), fixture.Url("/js/next.js")));
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier: without an import map a bare name is a
    /// <c>TypeError</c>, also when a file of that name lies beside the module. An absolute URL of any scheme resolves. The engine
    /// rejects every <c>import()</c> that could not load with a plain <c>Error</c>.
    /// </summary>
    [TestCase("import.meta.resolve('bare.js')", "TypeError")]
    [TestCase("await import('bare.js')", "Error")]
    [TestCase("await import('data:text/javascript,1')", "Error")]
    [TestCase("import.meta.resolve('data:text/javascript,1')", "data:text/javascript,1")]
    [TestCase("import.meta.resolve('other:a')", "other:a")]
    public async Task AModuleWorkerResolvesOnlyUrls(string call, string expected)
    {
        // The URL of the worker itself is no specifier, so it needs no "./".
        await using var fixture = await LoadedAsync("<title>worker</title>");
        fixture.Server
            .Map("/bare.js", _ => LoopbackResponse.Script(""))
            .Map("/asks.js", _ => LoopbackResponse.Script("let said; try { said = String(" + call + "); } catch (e) { said = e.name; } postMessage(said);"));

        await fixture.Page.EvaluateAsync("new Worker('asks.js', { type: 'module' }).onmessage = e => { window.said = e.data; }; void 0");

        (await fixture.Page.WaitForAsync("window.said", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("said")).Should().Be(expected);
        fixture.Server.Received.Should().NotContain(r => r.Path == "/bare.js");
    }

    [TestCase("meta.resolve('./a.js')", "/js/a.js")]
    [TestCase("meta.resolve('/a.js')", "/a.js")]
    [TestCase("meta.resolve('mapped')", "/lib/mapped.js")]
    public async Task ResolveAnswersTheUrlThatAnImportWouldLoad(string call, string url)
    {
        await using var fixture = await LoadedAsync("""
            <script type=importmap>{ "imports": { "mapped": "/lib/mapped.js" } }</script>
            <script type=module src=/js/meta.js></script>
            """);

        (await fixture.Page.EvaluateAsync<string>(call)).Should().Be(fixture.Url(url));
        fixture.Server.Received.Should().NotContain(r => r.Path == url);
    }

    [TestCase("meta.resolve('bare')")]
    [TestCase("meta.resolve('')")]
    [TestCase("meta.resolve()")]
    public async Task ResolveThrowsForWhatNoImportCouldLoad(string call)
    {
        await using var fixture = await LoadedAsync("<script type=module src=/js/meta.js></script>");

        (await fixture.Page.EvaluateAsync<string>("try { " + call + "; } catch (e) { e.constructor === TypeError ? 'TypeError' : String(e) }"))
            .Should().Be("TypeError");
    }

    [Test]
    public async Task TheObjectHasTheTwoPropertiesAndNoPrototype()
    {
        await using var fixture = await LoadedAsync("<script type=module>" + Meta + "</script>");

        (await fixture.Page.EvaluateAsync<string>("[Object.keys(meta), Object.getPrototypeOf(meta), meta.resolve.name, meta.resolve.length].join()"))
            .Should().Be("url,resolve,,resolve,1");
    }
}
