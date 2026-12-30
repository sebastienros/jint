using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

/// <summary>
/// What a relative <c>import()</c> resolves against. A script has a base URL of its own: an inline one takes the base URL of
/// its document when it is prepared (https://html.spec.whatwg.org/multipage/scripting.html#prepare-the-script-element), an
/// external one the URL it was fetched from. Without a script it is the base URL of the document
/// (https://html.spec.whatwg.org/multipage/webappapis.html#hostloadimportedmodule).
/// </summary>
public sealed class ImportBaseUrlTests
{
    private static readonly string[] Folders = ["/", "/sub/", "/later/", "/js/"];

    private static async Task<LoopbackPage> LoadedAsync(string html)
    {
        var fixture = await LoopbackPage.CreateAsync(server =>
        {
            foreach (var folder in Folders)
            {
                server.Map(folder + "dep.js", _ => LoopbackResponse.Script($"export const from = '{folder}';"));
                server.Map(folder + "classic.js", _ => LoopbackResponse.Script("window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e);"));
            }

            server.Map("/js/click.js", _ => LoopbackResponse.Script("document.getElementById('go').click();"));
            server.Map("/js/onclick.js", _ => LoopbackResponse.Script("document.getElementById('go').onclick();"));
            server.MapHtml("/page/", html);
            server.MapHtml("/", html);
        });
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    private static async Task<string?> ResultAsync(LoopbackPage fixture, string window)
        => await fixture.Page.EvaluateAndAwaitAsync<string>("(async () => String(await " + window + ".result))()");

    private const string Import = "<script>window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e);</script>";

    [TestCase(Import, "/", TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(classic)")]
    [TestCase("<base href=/sub/>" + Import, "/sub/", TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(own base)")]
    [TestCase("<base href=sub/>" + Import, "/sub/", TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(own relative base)")]
    [TestCase("<script src=/js/classic.js></script>", "/js/", TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(external)")]
    [TestCase("<script type=module>import { from } from './dep.js'; window.result = from;</script>", "/",
        TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(module)")]
    [TestCase("<script type=module>window.result = import('./dep.js').then(m => m.from);</script>", "/",
        TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(import in a module)")]
    [TestCase("<script>window.result = eval(\"import('./dep.js')\").then(m => m.from, e => 'failed: ' + e);</script>", "/",
        TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(eval)")]
    [TestCase("<script>window.result = new Promise(r => setTimeout(() => r(import('./dep.js')), 0)).then(m => m.from, e => 'failed: ' + e);</script>", "/",
        TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(timer)")]
    [TestCase("<script>window.result = Promise.resolve(new URL('x', document.baseURI).pathname);</script>", "/x",
        TestName = "ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(baseURI)")]
    public async Task ASrcdocFrameImportsFromTheBaseUrlOfItsContainer(string content, string expected)
    {
        await using var fixture = await LoadedAsync($"""<iframe srcdoc="{content.Replace("\"", "&quot;", StringComparison.Ordinal)}"></iframe>""");

        (await ResultAsync(fixture, "frames[0]")).Should().Be(expected);
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ASrcdocFrameTakesTheBaseElementOfItsContainer()
    {
        await using var fixture = await LoadedAsync($"""<base href=/sub/><iframe srcdoc="{Import}"></iframe>""");

        (await ResultAsync(fixture, "frames[0]")).Should().Be("/sub/");
    }

    [Test]
    public async Task ASrcdocFrameInASrcdocFrameTakesTheBaseUrlOfThePage()
    {
        await using var fixture = await LoadedAsync($"""<iframe srcdoc="<iframe srcdoc='{Import.Replace("'", "&amp;#39;", StringComparison.Ordinal)}'></iframe>"></iframe>""");

        (await ResultAsync(fixture, "frames[0].frames[0]")).Should().Be("/");
    }

    [Test]
    public async Task AScriptInsertedInAnAboutBlankFrameImportsFromTheBaseUrlOfItsCreator()
    {
        await using var fixture = await LoadedAsync("""
            <iframe></iframe>
            <script>
              const inner = frames[0].document.createElement('script');
              inner.textContent = "window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e);";
              frames[0].document.body.append(inner);
            </script>
            """);

        (await ResultAsync(fixture, "frames[0]")).Should().Be("/");
    }

    [Test]
    public async Task AnInlineScriptImportsFromTheBaseElementOfItsDocument()
    {
        await using var fixture = await LoadedAsync("<base href=/sub/>" + Import);

        (await ResultAsync(fixture, "window")).Should().Be("/sub/");
    }

    [Test]
    public async Task AnExternalScriptImportsFromItsOwnUrl()
    {
        await using var fixture = await LoadedAsync("<base href=/sub/><script src=/js/classic.js></script>");

        (await ResultAsync(fixture, "window")).Should().Be("/js/");
    }

    /// <summary>The base URL of a script is the one its document had when the script was prepared.</summary>
    [Test]
    public async Task AnInlineScriptKeepsTheBaseUrlItWasPreparedWith()
    {
        await using var fixture = await LoadedAsync("""
            <base id=base href=/sub/>
            <script>
              window.first = () => import('./dep.js').then(m => m.from, e => 'failed: ' + e);
              base.href = '/later/';
              history.pushState(null, '', '/page/');
            </script>
            <script>
              window.second = () => import('./dep.js').then(m => m.from, e => 'failed: ' + e);
              window.result = Promise.all([first(), second()]).then(all => all.join());
            </script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be("/sub/,/later/");
    }

    /// <summary>A handler that the page calls has no script, so the base URL is the one the document has now.</summary>
    [Test]
    public async Task AnEventHandlerImportsFromTheBaseUrlOfItsDocument()
    {
        await using var fixture = await LoadedAsync("""
            <base id=base href=/sub/>
            <button id=go onclick="window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e)">go</button>
            <script>setTimeout(() => { base.href = '/later/'; }, 0);</script>
            """);
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        await fixture.Page.ClickAsync("#go");

        (await ResultAsync(fixture, "window")).Should().Be("/later/");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#getting-the-current-value-of-the-event-handler takes the script away
    /// from the function, so that the first script that triggers a handler does not decide what its code imports.
    /// </summary>
    [TestCase("click()")]
    [TestCase("onclick()")]
    public async Task AnEventHandlerDoesNotImportFromTheUrlOfTheScriptThatTriggersIt(string trigger)
    {
        await using var fixture = await LoadedAsync("""
            <base href=/sub/>
            <button id=go onclick="window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e)">go</button>
            <script src=/js/trigger.js></script>
            """.Replace("trigger.js", trigger == "click()" ? "click.js" : "onclick.js", StringComparison.Ordinal));

        (await ResultAsync(fixture, "window")).Should().Be("/sub/");
    }

    /// <summary>Code that a handler makes belongs to the handler.</summary>
    [TestCase("eval(`import('./dep.js')`)")]
    [TestCase("(0, eval)(`import('./dep.js')`)")]
    [TestCase("new Function(`return import('./dep.js')`)()")]
    [TestCase("new Promise(r => setTimeout(() => r(import('./dep.js')), 0))")]
    public async Task CodeMadeInAnEventHandlerImportsFromTheBaseUrlOfTheDocument(string code)
    {
        await using var fixture = await LoadedAsync($$"""
            <base href=/sub/>
            <button id=go onclick="window.result = {{code}}.then(m => m.from, e => 'failed: ' + e)">go</button>
            <script src=/js/click.js></script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be("/sub/");
    }

    [Test]
    public async Task CodeOfTheHostImportsFromTheBaseUrlOfTheDocument()
    {
        await using var fixture = await LoadedAsync("<base href=/sub/>");

        (await fixture.Page.EvaluateAndAwaitAsync<string>("import('./dep.js').then(m => m.from, e => 'failed: ' + e)")).Should().Be("/sub/");
    }

    private const string Changed = "base.href = '/later/'";
    private const string Moved = "base.remove(); history.pushState(null, '', '/later/')";

    /// <summary>
    /// A script keeps its base URL, so one specifier always means one module to it. A handler and the host's code have the base
    /// URL of the document, which can change between two imports.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task TheSecondImportFollowsTheBaseUrlOfTheDocument([Values(Changed, Moved)] string change, [Values] bool host)
    {
        await using var fixture = await LoadedAsync("""
            <base id=base href=/sub/>
            <button id=go onclick="window.result = import('./dep.js').then(m => m.from, e => 'failed: ' + e)">go</button>
            """);

        async Task<string?> ImportAsync()
        {
            if (host) return await fixture.Page.EvaluateAndAwaitAsync<string>("import('./dep.js').then(m => m.from, e => 'failed: ' + e)");
            await fixture.Page.ClickAsync("#go");
            return await ResultAsync(fixture, "window");
        }

        (await ImportAsync()).Should().Be("/sub/");
        await fixture.Page.EvaluateAsync(change + "; void 0");
        (await ImportAsync()).Should().Be("/later/");
        (await ImportAsync()).Should().Be("/later/");
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    [Combinatorial]
    public async Task TheBaseUrlIsTheOneOfTheStartOfTheImport([Values(Changed, Moved)] string change, [Values] bool host)
    {
        await using var fixture = await LoadedAsync("""
            <base id=base href=/sub/>
            <button id=go onclick="(window.results ??= []).push(import('./dep.js').then(m => m.from, e => 'failed: ' + e))">go</button>
            """);
        var hold = new ResponseHold();
        fixture.Server.Map("/sub/dep.js", _ => LoopbackResponse.Script("export const from = '/sub/';").HeldBy(hold));

        Task ImportAsync() => host
            ? fixture.Page.EvaluateAsync("(window.results ??= []).push(import('./dep.js').then(m => m.from, e => 'failed: ' + e)); void 0")
            : fixture.Page.ClickAsync("#go");

        await ImportAsync();
        await hold.Reached;
        await fixture.Page.EvaluateAsync(change + "; void 0");
        await ImportAsync();
        hold.Release();

        (await fixture.Page.EvaluateAndAwaitAsync<string>("Promise.all(results).then(all => all.join())")
            .WaitAsync(TimeSpan.FromSeconds(30))).Should().Be("/sub/,/later/");
        fixture.Page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier: a scope of the import map is chosen by the base URL.
    /// </summary>
    [Test]
    public async Task TheScopeOfAnImportMapIsChosenByTheBaseUrlOfTheScript()
    {
        await using var fixture = await LoadedAsync("""
            <base href=/sub/>
            <script type=importmap>{ "imports": { "dep": "/dep.js" }, "scopes": { "/sub/": { "dep": "/later/dep.js" } } }</script>
            <script>window.result = import('dep').then(m => m.from, e => 'failed: ' + e);</script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be("/later/");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier: a scope is a prefix only when it ends with
    /// a slash. Any other is the URL of one script.
    /// </summary>
    [TestCase("/sub", "/sub/", "/")]
    [TestCase("/sub/a", "/sub/a.html", "/")]
    [TestCase("/sub/a.html", "/sub/a.html?b", "/")]
    [TestCase("/sub/a.html", "/sub/a.html", "/later/")]
    [TestCase("/sub/", "/sub/a.html", "/later/")]
    public async Task AScopeWithoutASlashAtItsEndIsOneUrl(string scope, string baseUrl, string expected)
    {
        await using var fixture = await LoadedAsync($$"""
            <base href="{{baseUrl}}">
            <script type=importmap>{ "imports": { "dep": "/dep.js" }, "scopes": { "{{scope}}": { "dep": "/later/dep.js" } } }</script>
            <script>window.result = import('dep').then(m => m.from, e => 'failed: ' + e);</script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be(expected);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier: a key and a specifier that are URLs are
    /// compared as URLs, the key against the base URL of the map and the specifier against that of the module.
    /// </summary>
    [TestCase("""{ "imports": { "/js/a.js": "/b.js" } }""", "./a.js", "/b.js")]
    [TestCase("""{ "imports": { "./a.js": "/b.js" } }""", "/a.js", "/b.js")]
    [TestCase("""{ "imports": { "./a.js": "/b.js" } }""", "./a.js", "/js/a.js")]
    [TestCase("""{ "imports": { "/js/": "/later/" } }""", "./x/a.js", "/later/x/a.js")]
    [TestCase("""{ "imports": { "data:text/": "/later/" } }""", "data:text/a.js", "data:text/a.js")]
    [TestCase("""{ "imports": { "data:text/a.js": "/b.js" } }""", "data:text/a.js", "/b.js")]
    [TestCase("""{ "imports": { "a": "/b.js" } }""", "a", "/b.js")]
    [TestCase("""{ "imports": { "a": "b.js" } }""", "a", "TypeError")]
    [TestCase("""{ "imports": { "a": 1 } }""", "a", "TypeError")]
    [TestCase("""{ "imports": { "/js/a.js": "b.js" } }""", "./a.js", "TypeError")]
    [TestCase("""{ "imports": { "a": "/b/" } }""", "a", "/b/")]
    [TestCase("""{ "imports": { "lib/": "/b.js" } }""", "lib/a.js", "TypeError")]
    [TestCase("""{ "imports": { "lib/": "/lib/" } }""", "lib/x/../a.js", "/lib/a.js")]
    [TestCase("""{ "imports": { "lib/": "/lib/" } }""", "lib/../a.js", "TypeError")]
    [TestCase("""{ "imports": { "lib/": "/lib/" } }""", "lib//a.js", "TypeError")]
    [TestCase("""{ "imports": { "lib/": "/lib/", "lib/x/": "/x/", "lib/x/a.js": "/a.js" } }""", "lib/x/a.js", "/a.js")]
    [TestCase("""{ "imports": { "lib/": "/lib/", "lib/x/": "/x/" } }""", "lib/x/a.js", "/x/a.js")]
    [TestCase("""{ "imports": { "lib/": "/lib/", "lib/x/": "x/" } }""", "lib/x/a.js", "TypeError")]
    [TestCase("""{ "imports": { "a": "/b.js" }, "scopes": { "/js/": { "a": "c.js" } } }""", "a", "TypeError")]
    [TestCase("""{ "imports": { "/js/a.js": "/b.js" }, "scopes": { "/js/": { "/js/a.js": "/c.js" } } }""", "./a.js", "/c.js")]
    [TestCase("""{ "imports": { "/js/a.js": "/b.js" }, "scopes": { "/js/": { "a": "/c.js" } } }""", "./a.js", "/b.js")]
    public async Task AnImportMapComparesUrlsAndNames(string map, string specifier, string expected)
    {
        await using var fixture = await LoadedAsync($$"""
            <script type=importmap>{{map}}</script>
            <base href=/js/>
            <script type=module>try { window.result = import.meta.resolve('{{specifier}}'); } catch (e) { window.result = e.name; }</script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be(expected.StartsWith('/') ? fixture.Url(expected) : expected);
    }

    [TestCase("""{ "scopes": [] }""", "'scopes' is not an object")]
    [TestCase("""{ "imports": { "": "/b.js" } }""", "empty name")]
    [TestCase("""{ "imports": { "a": "b.js" } }""", "'imports.a' names 'b.js'")]
    [TestCase("""{ "imports": { "lib/": "/b.js" } }""", "'imports.lib/' ends with '/'")]
    public async Task AnEntryOfAnImportMapThatIsNotUsableIsReported(string map, string message)
    {
        await using var fixture = await LoadedAsync("<script type=importmap>" + map + "</script>");

        fixture.Page.Errors.Should().ContainSingle().Which.Message.Should().Contain(message);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/scripting.html#prepare-the-script-element fetches the <c>src</c> of a module script
    /// as it is.
    /// </summary>
    [Test]
    public async Task AnImportMapDoesNotChangeTheSrcOfAScript()
    {
        await using var fixture = await LoadedAsync("""
            <script type=importmap>{ "imports": { "/js/classic.js": "/later/classic.js" } }</script>
            <script type=module src=/js/classic.js></script>
            """);

        (await ResultAsync(fixture, "window")).Should().Be("/js/");
    }

    /// <summary>A <c>src</c> that is empty is an error, and the text does not run in its place.</summary>
    [Test]
    public async Task AModuleScriptWithAnEmptySrcFails()
    {
        await using var fixture = await LoadedAsync(
            "<script type=module src='' onerror=\"window.result = 'error'\">window.result = 'ran';</script>");

        (await ResultAsync(fixture, "window")).Should().Be("error");
    }

    /// <summary>A module runs after the parse, but what it runs is what it was when it was prepared.</summary>
    [TestCase("<script type=module id=m>" + Kept + "</script><script>document.getElementById('m').textContent = 'window.result = 1';</script>")]
    [TestCase("<script type=module id=m>" + Kept + "</script><script>document.getElementById('m').textContent = '';</script>")]
    [TestCase("<script type=module id=m>" + Kept + "</script><script>document.getElementById('m').src = '/later/classic.js';</script>")]
    [TestCase("<script type=module id=m src=/js/classic.js></script><script>document.getElementById('m').src = '/later/classic.js';</script>")]
    [TestCase("<script>for (const set of [{ src: '/dep.js' }, { id: 'm', text: \"" + Kept + "\" }]) document.head.append(Object.assign("
        + "document.createElement('script'), { type: 'module', async: false }, set)); document.getElementById('m').text = 'window.result = 1';</script>")]
    public async Task AModuleScriptKeepsWhatItWasPreparedWith(string html)
    {
        await using var fixture = await LoadedAsync(html);

        (await fixture.Page.WaitForAsync("window.result", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await ResultAsync(fixture, "window")).Should().Be("/js/");
    }

    private const string Kept = "window.result = '/js/';";

    /// <summary>The name of the script is a different thing: an error still names the URL of the document.</summary>
    [Test]
    public async Task AnErrorInASrcdocFrameStillNamesItsDocument()
    {
        await using var fixture = await LoadedAsync("""
            <iframe srcdoc="<base href=/sub/><script>window.onerror = (message, file) => { window.result = file; return true; };</script><script>throw new Error('x');</script>"></iframe>
            """);

        (await ResultAsync(fixture, "frames[0]")).Should().Be("about:srcdoc");
    }
}
