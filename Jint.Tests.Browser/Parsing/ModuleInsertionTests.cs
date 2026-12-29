using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

/// <summary>
/// A script runs to its end before a task or another script does
/// (<a href="https://html.spec.whatwg.org/multipage/webappapis.html#event-loop-processing-model">event loop</a>), so a module
/// that a script brings into the page waits for that script, and the script does not wait for the module.
/// </summary>
public sealed class ModuleInsertionTests
{
    private const string Page = """
        <body><button id=button>x</button><script>
            globalThis.heard = [];
            globalThis.insert = kind => {
                setTimeout(() => heard.push('timer'), 0);
                const isFrame = kind.startsWith('frame'), element = document.createElement(isFrame ? 'iframe' : 'script');
                const text = "top.heard.push('module');" + (kind.endsWith('never') ? ' await new Promise(() => {});' : '');
                if (isFrame) element.srcdoc = '<script type=module>' + text + '</' + 'script>';
                else element.type = 'module';
                if (kind === 'external') element.src = '/module.js';
                else if (!isFrame) element.textContent = text;
                document.body.append(element);
                heard.push('inserted');
            };
        </script>
        """;

    // The scripts that a host evaluates, that the parser runs, and that an event calls. A module that never ends used to hold
    // them up until SubresourceTimeout.
    [Test]
    public async Task TheScriptThatInsertsAModuleEndsFirst(
        [Values("frame", "frame never", "inline", "inline never", "external")] string kind,
        [Values("evaluated", "parsed", "event")] string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server
                .MapHtml("/", Page + (script == "parsed" ? $"<script>insert('{kind}')</script>" : ""))
                .Map("/module.js", static _ => LoopbackResponse.Script("heard.push('module');")),
            configureBrowser: static options => options.SubresourceTimeout = TimeSpan.FromSeconds(1));
        await fixture.Page.NavigateAsync(fixture.Url("/"));

        if (script == "evaluated") await fixture.Page.EvaluateAsync($"insert('{kind}')");
        else if (script == "event")
        {
            await fixture.Page.EvaluateAsync($"button.onclick = () => insert('{kind}')");
            await fixture.Page.ClickAsync("#button");
        }

        (await fixture.Page.WaitForAsync("heard.length === 3", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard[0] + '|' + heard.slice(1).sort()")).Should().Be("inserted|module,timer");
    }

    // https://html.spec.whatwg.org/multipage/scripting.html#list-of-scripts-that-will-execute-in-order-as-soon-as-possible
    [Test]
    public async Task ScriptsThatAreNotAsyncRunInTheOrderOfTheirInsertion(
        [Values("inline module", "module", "classic")] string second,
        [Values("evaluated", "timer")] string script)
    {
        await using var fixture = await SlowModuleAsync();
        await fixture.Page.EvaluateAsync($$"""
            const insert = () => {
                add('module', '/slow.js');
                add({{second switch { "inline module" => "'module', null, `heard.push('second')`", "module" => "'module', '/second.js'", _ => "'', '/second.js'" }}});
                add('module', null, `heard.push('third')`);
            };
            {{(script == "timer" ? "setTimeout(insert, 0)" : "insert()")}};
            setTimeout(release, 50);
            """);

        (await fixture.Page.WaitForAsync("heard.length === 3", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("slow,second,third");
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AModuleThatFailsLetsTheNextOneRun()
    {
        await using var fixture = await SlowModuleAsync();
        await fixture.Page.EvaluateAsync("add('module', '/missing.js'); add('module', null, `heard.push('second')`)");
        (await fixture.Page.WaitForAsync("heard.length === 1", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
    }

    // A limit that stops a handler of a script is the end of that script, and the next one is run.
    [TestCase("add('module', '/second.js'); document.body.lastChild.onload = () => { for (;;); }", "second,third,fourth")]
    [TestCase("add('module', '/missing.js'); document.body.lastChild.onerror = () => { for (;;); }", "third,fourth")]
    [TestCase("add('module', null, `heard.push('first')`); add('', '/second.js'); document.body.lastChild.onload = () => { for (;;); }", "first,second,third,fourth")]
    public async Task AHandlerThatALimitStopsLetsTheNextScriptRun(string stopped, string heard)
    {
        await using var fixture = await SlowModuleAsync(static options => options.MaxTaskDuration = TimeSpan.FromSeconds(1));
        // The handler runs in the loop of the page, or in a look of the wait, which then gets the failure of the limit.
        await fixture.Page.EvaluateAsync("setTimeout(() => { " + stopped + "; add('module', null, `heard.push('third')`); }, 50)");
        var third = () => fixture.Page.WaitForAsync("heard.includes('third')", TimeSpan.FromSeconds(20));
        var stop = await Caught.ExceptionAsync(third);
        if (stop is not null) await third();
        await fixture.Page.EvaluateAsync("add('module', null, `heard.push('fourth')`)");
        await fixture.Page.WaitForAsync("heard.includes('fourth')", TimeSpan.FromSeconds(20));

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(heard);
        (stop is TimeoutException || fixture.Page.Errors.Any(static error => error.Kind == global::Jint.Browser.PageErrorKind.BudgetExceeded))
            .Should().BeTrue("the limit stopped the handler");
    }

    // HTML starts a module and goes on, also when it waits at an await of its own.
    [Test]
    public async Task AModuleThatWaitsAtAnAwaitLetsTheNextOneRun()
    {
        await using var fixture = await SlowModuleAsync();
        await fixture.Page.EvaluateAsync("""
            add('module', null, `await new Promise(resolve => globalThis.go = resolve); heard.push('first')`);
            add('module', null, `heard.push('second'); go()`);
            """);
        (await fixture.Page.WaitForAsync("heard.length === 2", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("second,first");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The scripts of the list are not among the modules that run at the end of the parse, and the load waits for them. No timer
    // runs before the parse has ended, or waits for a script of its own.
    [TestCase("add('module', '/slow.js'); add('module', '/second.js'); add('module', null, `heard.push('third')`); setTimeout(release, 50);", "",
        "end,slow,second,third,load")]
    [TestCase("add('module', '/slow.js'); add('', '/second.js'); setTimeout(release, 50);", "",
        "end,slow,second,load")]
    [TestCase("add('module', null, `heard.push('module')`); setTimeout(release, 50);", "<script src=/slow.js></script><script>heard.push('parsed')</script>",
        "end,module,slow,parsed,load")]
    public async Task ScriptsThatAParsedScriptInsertsRunInOrderBeforeTheLoad(string insert, string rest, string heard)
    {
        foreach (var frame in new[] { false, true })
        {
            var markup = "<body>" + Add + "<script>onload = () => heard.push('load'); " + insert + " heard.push('end')</script>" + rest;
            await using var fixture = await SlowModuleAsync(markup: frame ? "<body><iframe srcdoc=\"" + markup + "\"></iframe>" : markup);
            (await fixture.Page.WaitForAsync("top.heard.includes('load')", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
            (await fixture.Page.EvaluateAsync<string>("top.heard.join()")).Should().Be(heard, "of the order in {0}", frame ? "a frame" : "a page");
            fixture.Page.Errors.Should().BeEmpty();
        }
    }

    // The slow module gets no answer before the load, so nothing but the removal can end the wait of the page for the three.
    [Test]
    public async Task AFrameThatIsRemovedTakesItsWaitingScriptsWithIt()
    {
        await using var fixture = await SlowModuleAsync(static options => options.SubresourceTimeout = Jint.Tests.TestBudgets.WedgeCeiling,
            "<body>" + Add + "<iframe srcdoc=\"<body>" + Add + """
                <script>add('module', '/slow.js'); add('module', null, `heard.push('second')`); add('', '/second.js'); heard.push('end')</script>"></iframe>
                <script>
                    onload = () => heard.push('load');
                    const look = setInterval(() => {
                        if (!heard.includes('end')) return;
                        clearInterval(look);
                        document.querySelector('iframe').remove();
                        heard.push('removed');
                    }, 5);
                </script>
                """);
        (await fixture.Page.WaitForAsync("heard.includes('load')", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("end,removed,load");

        await ReleaseAsync(fixture);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("end,removed,load");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The inline module has nothing to wait for, but it runs after the script that inserts it and removes the frame.
    [TestCase("add('module', null, `heard.push('inline')`)")]
    [TestCase("add('module', null, `import '/slow.js'; heard.push('importer')`)")]
    [TestCase("add('', null, `import(top.location.origin + '/slow.js').then(() => heard.push('imported'))`)")]
    public async Task AModuleDoesNotRunInAFrameThatWasRemoved(string insert)
    {
        await using var fixture = await SlowModuleAsync(markup: "<body>" + Add + "<iframe srcdoc=\"<body>" + Add + "\"></iframe>");
        await fixture.Page.EvaluateAsync($"frames[0].{insert}; document.querySelector('iframe').remove(); heard.push('removed')");

        if (insert.Contains("slow", StringComparison.Ordinal)) await ReleaseAsync(fixture);
        else (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("removed");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The import of the frame never ends, whoever started it, and the load of the page does not wait for it.
    [TestCase("<script type=module src=/slow.js></script>")]
    [TestCase("<script type=module>import '/slow.js'; heard.push('importer')</script>")]
    [TestCase("<script>add('module', '/slow.js')</script>")]
    [TestCase("<script>import(top.location.origin + '/slow.js').then(() => heard.push('imported'))</script>")]
    public async Task APageLoadsWhenAFrameIsRemovedWhileItsModuleLoads(string module)
    {
        await using var fixture = await SlowModuleAsync(static options => options.SubresourceTimeout = Jint.Tests.TestBudgets.WedgeCeiling,
            "<body>" + Add + """
                <script>
                    onload = () => heard.push('load');
                    fetch('/asked').then(response => response.text()).then(() => {
                        document.querySelector('iframe').remove();
                        heard.push('removed');
                    });
                </script>
                <iframe srcdoc="<body>
                """ + Add + module + "\"></iframe>");
        (await fixture.Page.WaitForAsync("heard.length === 2", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();

        await ReleaseAsync(fixture);
        (await fixture.Page.EvaluateAsync<string>("heard.sort().join()")).Should().Be("load,removed");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // With a loader of the host, the page and its frames share one module map, so the record that the page gets can come from
    // a frame that is gone. Who imports decides, and not who was first.
    [TestCase("frames[0].load('frame')", "load('page')", "module,frame 1,page 1")]
    [TestCase("frames[0].load('frame'); load('page')", "", "module,page 1")]
    public async Task APageImportsAModuleThatARemovedFrameImportedFirst(string before, string after, string heard)
    {
        const string Load = "<script>globalThis.heard = top.heard ??= []; globalThis.load = who => import('shared').then(shared => heard.push(`${who} ${shared.value}`));</script>";
        await using var fixture = await LoopbackPage.CreateAsync(
            static server => server.MapHtml("/", $"<body>{Load}<iframe srcdoc=\"{Load}\"></iframe>"),
            configureBrowser: static options => options.ConfigureEngine(static engine => engine.UseModules(new HostModuleLoader())));
        await fixture.Page.NavigateAsync(fixture.Url("/"));

        if (after.Length != 0)
        {
            await fixture.Page.EvaluateAsync(before);
            (await fixture.Page.WaitForAsync("heard.length === 2", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
            before = "";
        }
        await fixture.Page.EvaluateAsync($"{before}; document.querySelector('iframe').remove(); {after}");

        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(heard);
        fixture.Page.Errors.Should().BeEmpty();
    }

    private sealed class HostModuleLoader : Jint.Runtime.Modules.ModuleLoader
    {
        public override Jint.Runtime.Modules.ResolvedSpecifier Resolve(string? referencingModuleLocation, Jint.Runtime.Modules.ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, Jint.Runtime.Modules.SpecifierType.Bare);

        protected override string LoadModuleContents(Engine engine, Jint.Runtime.Modules.ResolvedSpecifier resolved)
            => "heard.push('module'); export const value = 1;";
    }

    /// <summary>
    /// Lets the server answer <c>/slow.js</c>, and returns when the page has read the answer, has fetched something else after
    /// it and has nothing left to run.
    /// </summary>
    private static async Task ReleaseAsync(LoopbackPage fixture)
    {
        await fixture.Page.EvaluateAsync("release()");
        using var ceiling = new CancellationTokenSource(Jint.Tests.TestBudgets.WedgeCeiling);
        // The log knows the length of a body once the page has read it.
        while (!fixture.Page.Requests.Any(static request => request.Url.EndsWith("/slow.js", StringComparison.Ordinal) && request.BodyLength > 0))
            await Task.Delay(1, ceiling.Token);
        await fixture.Page.EvaluateAsync("release()");
        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
    }

    // The slow one gets its answer only when the other one has run.
    [Test]
    public async Task AnAsyncModuleDoesNotWaitForTheOneBefore([Values(true, false)] bool first)
    {
        await using var fixture = await SlowModuleAsync();
        await fixture.Page.EvaluateAsync($$"""
            add('module', '/slow.js', '', {{(first ? "true" : "false")}});
            add('module', null, `heard.push('second'); release()`, {{(first ? "false" : "true")}});
            """);

        (await fixture.Page.WaitForAsync("heard.length === 2", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("second,slow");
        fixture.Page.Errors.Should().BeEmpty();
    }

    private const string Add = """
        <script>
            globalThis.heard = top.heard ??= [];
            globalThis.release = () => fetch('/release');
            globalThis.add = (type, src, text, async = false) => {
                const script = document.createElement('script');
                script.type = type;
                script.async = async;
                if (src) script.src = src; else script.textContent = text;
                document.body.append(script);
            };
        </script>
        """;

    /// <summary>
    /// A page with <c>add(type, src, text, async)</c>, and <c>/slow.js</c> that is held until <c>release()</c>. The server answers
    /// <c>/asked</c> when it has been asked for <c>/slow.js</c>.
    /// </summary>
    private static async Task<LoopbackPage> SlowModuleAsync(Action<global::Jint.Browser.BrowserOptions>? configure = null, string markup = "<body>" + Add)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new ResponseHold();
        var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", markup)
            .Map("/asked", _ => LoopbackResponse.Text("asked").HeldBy(asked, headers: true))
            .Map("/release", _ => { released.TrySetResult(); return LoopbackResponse.Html(""); })
            .Map("/second.js", static _ => LoopbackResponse.Script("heard.push('second')"))
            .Map("/slow.js", _ => new LoopbackResponse
            {
                Body = "heard.push('slow')",
                WriteBodyAsync = async (stream, token) =>
                {
                    asked.Release();
                    await released.Task.WaitAsync(token);
                    await stream.WriteAsync("heard.push('slow')"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/javascript")), configureBrowser: configure);
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    // The load of the frame waits for its module, and the page hears it after the script.
    [Test]
    public async Task AFrameWithAModuleLoadsAfterTheScriptThatInsertedIt()
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server.MapHtml("/", "<body>"));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        await fixture.Page.EvaluateAsync("""
            globalThis.heard = [];
            const frame = document.createElement('iframe');
            frame.srcdoc = "<script type=module>top.heard.push('module 1')</" + "script><script type=module>top.heard.push('module 2'); onload = () => top.heard.push('load')</" + "script>";
            frame.onload = () => heard.push('element');
            document.body.append(frame);
            heard.push('inserted');
            """);

        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("inserted,module 1,module 2,load,element");
        fixture.Page.Errors.Should().BeEmpty();
    }
}
