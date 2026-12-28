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
