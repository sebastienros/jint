using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The end of the load of a frame that leaves the page meanwhile. The events of a document that is not fully active stop
/// where they are, the element hears no <c>load</c> for it, and nobody waits for it.
/// </summary>
public sealed class RemovedFrameLoadTests
{
    // https://html.spec.whatwg.org/multipage/parsing.html#the-end, and
    // https://html.spec.whatwg.org/multipage/document-lifecycle.html#completely-finish-loading for the element.
    [TestCase("", "interactive,DOMContentLoaded,complete,load,pageshow,element")]
    [TestCase("interactive", "interactive")]
    [TestCase("DOMContentLoaded", "interactive,DOMContentLoaded")]
    [TestCase("complete", "interactive,DOMContentLoaded,complete")]
    [TestCase("load", "interactive,DOMContentLoaded,complete,load")]
    [TestCase("pageshow", "interactive,DOMContentLoaded,complete,load,pageshow")]
    public async Task AFrameThatIsRemovedDuringItsLoadHearsNoMore(string removedAt, string expected)
        => (await RunAsync($$"""
            const child = document.createElement('iframe');
            child.onload = () => heard.push('element');
            child.srcdoc = `<script>{{Listen}}</` + `script>`;
            window.removeAt = '{{removedAt}}';
            document.body.append(child);
            """)).Should().Be(expected);

    // The outer document has nothing left to wait for.
    [TestCase("DOMContentLoaded", "inner DOMContentLoaded,outer load,outer element")]
    [TestCase("load", "inner DOMContentLoaded,inner load,outer load,outer element")]
    public async Task ADocumentLoadsWhenAFrameInItIsRemoved(string removedAt, string expected)
        => (await RunAsync($$"""
            const outerFrame = document.createElement('iframe');
            outerFrame.onload = () => heard.push('outer element');
            outerFrame.srcdoc = `<script>window.heard = parent.heard; onload = () => heard.push('outer load')</` + `script><iframe srcdoc="<script>
                const heard = parent.heard, element = frameElement;
                document.addEventListener('DOMContentLoaded', () => { heard.push('inner DOMContentLoaded'); '{{removedAt}}' === 'load' || element.remove(); });
                onload = () => { heard.push('inner load'); element.remove(); };
                </` + `script>"></iframe>`;
            document.body.append(outerFrame);
            """)).Should().Be(expected);

    // The module of the inner frame never ends, and the outer document waits for it until it is gone. It starts in a job,
    // because a module that starts under a script holds that script up.
    [TestCase("nested.remove()")]
    [TestCase("nested.srcdoc = ''")]
    [TestCase("nested.parentNode.textContent = ''")]
    public async Task ADocumentLoadsWhenAFrameWithAPendingModuleIsGone(string leave)
        => (await RunAsync($$"""
            await null;
            const outerFrame = document.createElement('iframe');
            outerFrame.onload = () => heard.push('outer element');
            outerFrame.srcdoc = `<script>onload = () => parent.heard.push('outer load')</` + `script><iframe srcdoc="{{Module}}"></iframe>`;
            document.body.append(outerFrame);
            await new Promise(resolve => setTimeout(resolve, 20));
            heard.push('waits');
            const nested = outerFrame.contentDocument.querySelector('iframe');
            {{leave}};
            """)).Should().Be("waits,outer load,outer element");

    // A page that waits for the limit of the module, three seconds here, gets to its end after the timer.
    [TestCase("frame.remove()", "<iframe srcdoc=\"MODULE\"></iframe>")]
    [TestCase("frame.srcdoc = ''", "<iframe srcdoc=\"MODULE\"></iframe>")]
    [TestCase("frame.remove()", "<iframe srcdoc=\"<iframe srcdoc='MODULE'></iframe>\"></iframe>")]
    public async Task ThePageLoadsWhenAFrameWithAPendingModuleIsGone(string leave, string markup)
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/", $$"""
                <body><script>
                    globalThis.heard = [];
                    globalThis.started = () => setTimeout(() => { heard.push('leaves'); const frame = document.querySelector('iframe'); {{leave}}; setTimeout(() => heard.push('late'), 1000); }, 0);
                    onload = () => heard.push('load');
                </script>{{markup.Replace("MODULE", Module.Replace("await", "top.started(); await", StringComparison.Ordinal), StringComparison.Ordinal)}}
                """),
            configureBrowser: static options => options.SubresourceTimeout = TimeSpan.FromSeconds(3));

        await fixture.Page.NavigateAsync(fixture.Url("/"));
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("leaves,load");
        fixture.Page.Errors.Should().BeEmpty();
    }

    private const string Module = "<script type=module>await new Promise(() => {})</script>";

    private const string Listen = """
        const heard = parent.heard, element = frameElement, removeAt = parent.removeAt;
        const hear = name => { heard.push(name); if (name === removeAt) element.remove(); };
        document.addEventListener('readystatechange', () => hear(document.readyState));
        document.addEventListener('DOMContentLoaded', () => hear('DOMContentLoaded'));
        for (const type of ['load', 'pageshow']) addEventListener(type, () => hear(type));
        """;

    // The script of the page publishes what the frames write to.
    private static Task<string?> RunAsync(string script)
        => RemovedFrameScriptTests.RunAsync("window.heard = heard;\n" + script.Replace(Module, Module.Replace("</", "</` + `", StringComparison.Ordinal), StringComparison.Ordinal));
}
