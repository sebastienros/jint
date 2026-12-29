using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

public class FrameScriptTests
{
    [Test]
    public async Task TheLastChildLocationRequestInATurnWins()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<!doctype html><iframe id=f src=/child></iframe>")
            .MapHtml("/child", "<!doctype html><title>Child</title>")
            .MapHtml("/next", "<!doctype html><title>Next</title>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        await loopback.Page.EvaluateAsync("""
            f.contentWindow.location.assign('/never-load');
            f.contentWindow.location.replace('/next');
            """);

        (await loopback.Page.WaitForAsync("f.contentWindow.location.pathname === '/next'", TimeSpan.FromSeconds(30))).Should().BeTrue();
        loopback.Page.Requests.Should().NotContain(request => request.Url.EndsWith("/never-load", StringComparison.Ordinal));
        loopback.Page.Errors.Should().BeEmpty();
    }

    [TestCase("replace")]
    [TestCase("assign")]
    [TestCase("href")]
    public async Task ChildLocationNavigationLoadsOnlyTheChildWithoutChangingItsSourceAttribute(string operation)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<!doctype html><title>Parent</title><iframe id=f src=/child></iframe>")
            .MapHtml("/child", "<!doctype html><title>Child</title>")
            .MapHtml("/next", "<!doctype html><title>Next</title><script>parent.childArrived = location.pathname;</script>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        await loopback.Page.EvaluateAsync(operation == "href"
            ? "f.contentWindow.location.href = '/next'"
            : $"f.contentWindow.location.{operation}('/next')");

        (await loopback.Page.WaitForAsync("window.childArrived === '/next'", TimeSpan.FromSeconds(30))).Should().BeTrue();
        loopback.Page.Url.Should().Be(loopback.Url("/"));
        (await loopback.Page.TitleAsync()).Should().Be("Parent");
        (await loopback.Page.EvaluateAsync<string>("f.getAttribute('src')")).Should().Be("/child");
        (await loopback.Page.EvaluateAsync<string>("f.contentWindow.location.pathname")).Should().Be("/next");
        loopback.Page.Errors.Should().BeEmpty();
    }

    [TestCase("/side.html")]
    [TestCase("http://[bad")]
    public async Task AnUnresolvableSourceKeepsARealInitialBlankNavigable(string source)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<iframe id=f src='" + source + "'></iframe>");
        (await page.EvaluateAsync<bool>("""
            window.length === 1 && frames[0] === f.contentWindow &&
            f.contentDocument === frames[0].document &&
            frames[0].document.URL === 'about:blank' && frames[0].document.body !== null &&
            frames[0].parent === window && frames[0].document.defaultView === frames[0]
            """)).Should().BeTrue();
        (await page.EvaluateAsync<string>("f.getAttribute('src')")).Should().Be(source);
        page.MainFrame.Frames.Single().Url.Should().Be(source);
        page.MainFrame.Frames.Single().IsScripted.Should().BeTrue("the blank document has the origin of its creator");
        page.Requests.Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task GrandchildResourcesFinishBeforeItsScriptAndTheParentScript()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/grandchild.css", _ => LoopbackResponse.Css("body { font-size: 33px; }"))
            .MapHtml("/grandchild", "<link rel=stylesheet href=/grandchild.css><body><script>window.sawStyle = document.querySelector('link').sheet.cssRules.length === 1;</script>")
            .MapHtml("/child", "<iframe src=/grandchild></iframe><script>window.sawGrandchild = frames[0].sawStyle;</script>")
            .MapHtml("/", "<iframe src=/child></iframe><script>window.sawChild = frames[0].sawGrandchild;</script>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("sawChild && frames[0].sawGrandchild && frames[0].frames[0].sawStyle")).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ChildResourcesPrepareAtTheirOwnParserBoundary()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/child.css", _ => LoopbackResponse.Css("body { font-size: 33px; }"))
            .MapHtml("/child", "<link rel=stylesheet href=/child.css><body><script>window.sawChildStyle = document.querySelector('link').sheet.cssRules.length === 1;</script>")
            .MapHtml("/", "<iframe src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("frames[0].sawChildStyle")).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ChildImportMapDoesNotReplaceThePrincipalMap()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/right.js", _ => LoopbackResponse.Script("export const value = 42;"))
            .MapHtml("/child", "<script type=importmap>{\"imports\":{\"dep\":\"/wrong.js\"}}</script>")
            .MapHtml("/", """
                <iframe src=/child></iframe>
                <script type=importmap>{"imports":{"dep":"/right.js"}}</script>
                <script type=module>import { value } from 'dep'; window.importedValue = value;</script>
                """));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<int>("importedValue")).Should().Be(42);
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ChildModuleScriptsExecuteOnlyInTheirDocumentRealm()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", "<script type=module>window.childModuleRan = document.defaultView === window;</script>")
            .MapHtml("/", "<iframe src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("""
            var child = frames[0].document;
            var script = child.createElement('script');
            script.type = 'module';
            script.textContent = 'window.dynamicChildModuleRan = document.defaultView === window';
            child.body.append(script);
            """);
        (await loopback.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>(
            """
            frames[0].childModuleRan && frames[0].dynamicChildModuleRan &&
            typeof childModuleRan === 'undefined' && typeof dynamicChildModuleRan === 'undefined'
            """))
            .Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ChildLocationReplaceExecutesAnExternalModuleAndMessagesItsParent()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", """
                <!doctype html><script>
                window.callback = null;
                addEventListener('message', e => {
                    callback = {data:e.data, source:e.source === f.contentWindow, origin:e.origin};
                });
                </script><iframe id=f src=/child></iframe>
                """)
            .MapHtml("/child", "<!doctype html><title>Before callback</title>")
            .MapHtml("/tenant/openapi-oidc-silent.html", """
                <!doctype html>
                <script type="module" src="Scripts/auth/callback.js" data-silent></script>
                """)
            .Map("/tenant/Scripts/auth/callback.js", _ => LoopbackResponse.Script("""
                import { label } from './dependency.js';
                await Promise.resolve();
                parent.postMessage({
                    label, query:location.search, path:document.location.pathname,
                    child:window === document.defaultView && window !== parent,
                    module:document.currentScript === null,
                    silent:document.querySelector('script[data-silent]') !== null
                }, location.origin);
                """))
            .Map("/tenant/Scripts/auth/dependency.js", _ => LoopbackResponse.Script("export const label = 'signed-in';")),
            configureBrowser: options => options.SubresourceTimeout = TimeSpan.FromSeconds(2));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("f.contentWindow.location.replace('/tenant/openapi-oidc-silent.html?code=test&state=state')");

        (await loopback.Page.WaitForAsync("callback !== null", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("""
            callback.source && callback.origin === location.origin && callback.data.child &&
            callback.data.module && callback.data.silent && callback.data.label === 'signed-in' &&
            callback.data.query === '?code=test&state=state' &&
            callback.data.path === '/tenant/openapi-oidc-silent.html'
            """)).Should().BeTrue();
        loopback.Page.Url.Should().Be(loopback.Url("/"));
        loopback.Page.Requests.Should().Contain(request => request.Url.EndsWith("/tenant/Scripts/auth/callback.js", StringComparison.Ordinal));
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ModuleMapsAndImportsAreIndependentAcrossDocuments()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/shared.js", _ => LoopbackResponse.Script("""
                window.runs = (window.runs || 0) + 1;
                export const name = document.title;
                export const array = [];
                """))
            .Map("/child-dep.js", _ => LoopbackResponse.Script("export const value = 'child-dependency';"))
            .Map("/parent-dep.js", _ => LoopbackResponse.Script("export const value = 'parent-dependency';"))
            .MapHtml("/child", """
                <title>child</title>
                <script type=importmap>{"imports":{"dep":"/child-dep.js"}}</script>
                <script type=module>
                import { name, array } from '/shared.js'; import { value } from 'dep';
                window.moduleName = name; window.moduleArray = array; window.dep = value;
                window.importAgain = () => import('/shared.js');
                </script>
                """)
            .MapHtml("/", """
                <title>parent</title><iframe src=/child></iframe>
                <script type=importmap>{"imports":{"dep":"/parent-dep.js"}}</script>
                <script type=module>
                import { name, array } from '/shared.js'; import { value } from 'dep';
                window.moduleName = name; window.moduleArray = array; window.dep = value;
                </script>
                """));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("frames[0].importAgain().then(ns => window.again = ns.array === frames[0].moduleArray)");
        (await loopback.Page.WaitForAsync("window.again === true", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("""
            moduleName === 'parent' && frames[0].moduleName === 'child' &&
            dep === 'parent-dependency' && frames[0].dep === 'child-dependency' &&
            runs === 1 && frames[0].runs === 1 &&
            frames[0].moduleArray instanceof frames[0].Array &&
            !(frames[0].moduleArray instanceof Array) && moduleArray !== frames[0].moduleArray
            """)).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task QueuedFrameNavigationWaitsForNestedModulesBeforeLoad()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<!doctype html><iframe id=f></iframe>")
            .MapHtml("/outer", """
                <script>
                window.dcl = 0;
                document.addEventListener('DOMContentLoaded', () => dcl++);
                onload = () => {parent.loaded = frames[0].done && dcl === 1;};
                </script><iframe src=/inner></iframe>
                """)
            .MapHtml("/inner", """
                <script type=module>
                await new Promise(resolve => setTimeout(resolve, 0));
                window.done = true;
                </script>
                """));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("f.contentWindow.location.replace('/outer')");
        (await loopback.Page.WaitForAsync("window.loaded === true", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>("f.contentDocument.readyState")).Should().Be("complete");
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AQueuedFrameModuleTimeoutReportsTheFailureAndReleasesReadiness()
    {
        // The limit applies to the fetch of the child as well. This client has the answer at once, without a socket,
        // so only the module can exceed it.
        using var client = new HttpClient(new MarkupHandler("<script type=module>await new Promise(() => {});</script>"));
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { SubresourceTimeout = TimeSpan.FromMilliseconds(100) });
        await using var context = await browser.NewContextAsync(new BrowserContextOptions { HttpClient = client });
        var page = await context.NewPageAsync();
        await page.SetContentAsync("<!doctype html><iframe id=f></iframe>", "https://frames.test/");
        await page.EvaluateAsync("window.loads=0;f.onload=()=>loads++;f.contentWindow.location.replace('/child')");
        (await page.WaitForAsync("loads === 1", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await page.EvaluateAsync<string>("f.contentDocument.readyState")).Should().Be("complete");
        page.Errors.Should().ContainSingle(error => error.Kind == PageErrorKind.ScriptError
            && error.Message.Contains("did not finish loading within", StringComparison.Ordinal));
    }

    /// <summary>Answers every request with one document, before the send returns.</summary>
    private sealed class MarkupHandler(string markup) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(markup, System.Text.Encoding.UTF8, "text/html"),
            });
    }

    [Test]
    public async Task WindowMessagesReplyToTheSendingFrameAndEnforceTargetOrigins()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", """
                <script>
                window.messages=[];
                addEventListener('message', e => {
                    messages.push(e.source === f.contentWindow);
                    e.source.postMessage({reply:e.data.value}, {targetOrigin:location.origin});
                });
                </script><iframe id=f src=/child></iframe>
                """)
            .MapHtml("/child", """
                <script>
                addEventListener('message', e => {
                    window.reply = e.data.reply;
                    window.parentSource = e.source === parent;
                    window.localArray = e.data instanceof Object;
                });
                parent.postMessage('discarded', 'https://example.test');
                const payload={value:'before'};
                parent.postMessage(payload, location.origin);
                payload.value='after';
                </script>
                """));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.WaitForAsync("frames[0].reply === 'before'", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("messages.length === 1 && messages[0] && frames[0].parentSource && frames[0].localArray"))
            .Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AFrameCreatedAfterPageLoadRunsItsScriptAndLoadsOnce(bool srcdoc)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<!doctype html><title>parent</title>")
            .MapHtml("/child", "<!doctype html><script>parent.scriptRuns++; var answer = 42;</script>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("""
            var loads = 0; var scriptRuns = 0;
            var f = document.createElement('iframe');
            f.onload = () => { loads++; window.answer = f.contentWindow.answer; };
            """ + (srcdoc
                ? "f.srcdoc = '<script>parent.scriptRuns++; var answer = 42;</script>';"
                : "f.src = '/child';") + "document.body.append(f);");
        (await loopback.Page.WaitForAsync("loads > 0", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("loads === 1 && scriptRuns === 1 && answer === 42 && f.contentDocument.readyState === 'complete'"))
            .Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SandboxedFrameScriptsStayDisabled(bool srcdoc)
    {
        const string child = "<!doctype html><script>parent.leaked = true;</script><button onclick='parent.leaked = true'>test</button>";
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", child)
            .MapHtml("/", srcdoc
                ? "<!doctype html><iframe sandbox srcdoc=\"" + child + "\"></iframe>"
                : "<!doctype html><iframe sandbox src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("document.querySelector('iframe').contentDocument === null")).Should().BeTrue();
        await loopback.Page.RunOnLoopAsync(engine =>
        {
            var runtime = global::Jint.Browser.Runtime.PageRuntime.Find(engine)!;
            var frame = global::Jint.Browser.Dom.DomSelectors.QuerySelector(runtime.Dom, runtime.Document!, "iframe")!;
            var childDocument = global::Jint.Browser.Dom.DomBrowsingContext.OfFrame(frame)!.Active!;
            engine.SetValue("sandboxChildForHostTest", runtime.Dom.WrapNodeValue(childDocument));
            engine.Evaluate("sandboxChildForHostTest.querySelector('button').dispatchEvent(new Event('click'))");
            return true;
        });
        (await loopback.Page.EvaluateAsync<bool>("typeof leaked === 'undefined'")).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFrameSaysWhetherItsScriptsRun()
    {
        const string child = "<!doctype html><script>parent.postMessage(name, '*');</script>";
        using var other = new LoopbackServer();
        other.MapHtml("/child", child);
        await using var loopback = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/child", child)
                .MapHtml("/", $"""
                    <!doctype html><script>var ran = []; onmessage = e => ran.push(e.data);</script>
                    <iframe name=same src=/child></iframe>
                    <iframe name=inline srcdoc="{child}"></iframe>
                    <iframe name=sandboxed src=/child sandbox=allow-scripts></iframe>
                    <iframe name=foreign src="{other.Url("/child")}"></iframe>
                    """),
            context => context.UrlFilter = uri => uri.IsLoopback);

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.WaitForAsync("ran.length >= 2", TestBudgets.WedgeCeiling)).Should().BeTrue();
        var ran = await loopback.Page.EvaluateAsync<string>("ran.sort().join()");
        ran.Should().Be("inline,same");
        other.Received.Should().ContainSingle(request => request.Path == "/child", "the document of the other origin loads");
        string.Join(",", loopback.Page.MainFrame.Frames.Where(frame => frame.IsScripted).Select(frame => frame.Name).Order())
            .Should().Be(ran);
        loopback.Page.MainFrame.IsScripted.Should().BeTrue();

        // What Emulation.setScriptExecutionDisabled sets. It counts from the next document.
        loopback.Page.Emulation.ScriptExecutionDisabled = true;
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        loopback.Page.MainFrame.Frames.Should().HaveCount(4);
        loopback.Page.MainFrame.Frames.Append(loopback.Page.MainFrame).Should().NotContain(frame => frame.IsScripted);
    }

    [Test]
    public async Task ChildMarkupHandlersUseTheirOwnGlobal()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", """
                <!doctype html><title>child</title><body onload="window.loaded = document.title">
                <button onclick="window.clicked = document.title">test</button>
                """)
            .MapHtml("/", "<!doctype html><iframe src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.EvaluateAsync("frames[0].document.querySelector('button').dispatchEvent(new Event('click'))");
        (await loopback.Page.EvaluateAsync<bool>("frames[0].loaded === 'child' && frames[0].clicked === 'child' && typeof loaded === 'undefined' && typeof clicked === 'undefined'"))
            .Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AChildScriptBudgetFailureDoesNotEndTheDocumentLoad()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/child", "<!doctype html><script>while (true) {}</script><script>var continued = true;</script>")
                .MapHtml("/", "<!doctype html><iframe src=/child></iframe><script>var continued = true;</script>"),
            configureBrowser: options => options.MaxTaskDuration = TimeSpan.FromMilliseconds(100));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("continued && frames[0].continued")).Should().BeTrue();
        loopback.Page.Errors.Should().ContainSingle(e => e.Kind == PageErrorKind.BudgetExceeded);
    }

    [Test]
    public async Task ClassicScriptsUseTheirDocumentGlobalAndIntrinsics()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/child/deferred.js", _ => LoopbackResponse.Script("order.push('defer');"))
            .MapHtml("/child/page", """
                <!doctype html><script>
                var order = ['inline'];
                const lexical = 42;
                window.read = () => lexical;
                window.scriptOwner = document.currentScript.ownerDocument === document;
                window.hadFrameElement = frameElement !== null;
                window.array = [];
                window.error = new Error('child');
                window.parentSecret = typeof secret;
                window.same = window === self && self === globalThis && frames === window;
                </script><script defer src="deferred.js"></script><p id=child>child</p>
                """)
            .MapHtml("/", """
                <!doctype html><script>var secret = 'parent';</script>
                <iframe id=f src=/child/page></iframe>
                <script>window.restored = document.currentScript.ownerDocument === document;</script>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("""
            (() => {
              const w = frames[0];
              return w.same && w.scriptOwner && w.hadFrameElement && restored && w.read() === 42
                && w.parentSecret === 'undefined' && w.order.join() === 'inline,defer'
                && w.array instanceof w.Array && !(w.array instanceof Array)
                && w.error instanceof w.Error && !(w.error instanceof Error)
                && w.eval('globalThis') === w && w.Function('return globalThis')() === w
                && w instanceof w.Window && !(w instanceof Window)
                && w.document.defaultView === w && w.child === w.document.getElementById('child')
                && typeof child === 'undefined';
            })()
            """)).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task NestedFramesUseTheirImmediateParentAndIndependentWindowListeners()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/inner", """
                <!doctype html><script>
                var events = [];
                document.addEventListener('DOMContentLoaded', () => events.push('dcl'));
                addEventListener('load', e => events.push('load:' + (e.target === document && e.currentTarget === window)));
                onload = () => events.push('handler');
                var parentTitle = parent.document.title;
                </script>
                """)
            .MapHtml("/outer", "<!doctype html><title>outer</title><iframe src=/inner></iframe>")
            .MapHtml("/", "<!doctype html><title>top</title><iframe src=/outer></iframe>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>("""
            (() => {
              const a = frames[0], b = a.frames[0];
              return b.parent === a && b.top === window && b.parentTitle === 'outer'
                && b.frameElement === a.document.querySelector('iframe')
                && b.events.join() === 'dcl,load:true,handler'
                && a.length === 1 && b.length === 0 && window.onload === null;
            })()
            """)).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AChildScriptErrorReachesOnlyItsOwnWindowAndParsingContinues()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", """
                <!doctype html><script>
                var errors = [];
                addEventListener('error', e => { errors.push(e.error instanceof Error); e.preventDefault(); });
                throw new Error('child failure');
                </script><script>var continued = true;</script>
                """)
            .MapHtml("/", """
                <!doctype html><script>var errors = []; onerror = e => errors.push(e);</script>
                <iframe src=/child></iframe><script>var continued = true;</script>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>(
            "errors.length === 0 && frames[0].errors.join() === 'true' && continued && frames[0].continued"))
            .Should().BeTrue();
        loopback.Page.Errors.Should().ContainSingle(e => e.Kind == PageErrorKind.ScriptError);
    }

    [Test]
    public async Task ChildTimersAndMicrotasksKeepTheirGlobalAfterTheParse()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", """
                <!doctype html><script>
                var result = [];
                Promise.resolve().then(() => result.push(document.title));
                setTimeout(() => { result.push(window === globalThis); window.done = true; }, 0);
                </script><title>child</title>
                """)
            .MapHtml("/", "<!doctype html><title>parent</title><iframe src=/child></iframe>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.WaitForAsync("frames[0].done === true", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("frames[0].result[1] === true && typeof result === 'undefined'"))
            .Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }
}
