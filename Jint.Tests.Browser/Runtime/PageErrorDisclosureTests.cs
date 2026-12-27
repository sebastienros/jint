using Jint.Browser;
using Jint.Native.Symbol;
using Jint.Runtime;

namespace Jint.Tests.Browser.Runtime;

// The test namespace sits under Jint.Tests.Browser, so the bare name Browser binds to that namespace rather
// than to the type. The alias belongs inside the namespace declaration, where it wins that lookup.
using Browser = global::Jint.Browser.Browser;

/// <summary>
/// What a page reads of an error under <c>CatchClrExceptions</c>: the message of one that the browser's own function
/// raised, and nothing of one that came from code of the embedder.
/// </summary>
public sealed class PageErrorDisclosureTests
{
    private static Task<string?> CaughtError(Page page, string call)
        => page.EvaluateAsync<string>($"(() => {{ try {{ {call}; return 'no error'; }} catch (e) {{ return [e instanceof TypeError, e.name, e.message].join(); }} }})()");

    [TestCase("location.href = Symbol()")]
    [TestCase("location.assign(Symbol())")]
    [TestCase("window.location = Symbol()")]
    [TestCase("window.name = Symbol()")]
    [TestCase("open(Symbol())")]
    [TestCase("alert(Symbol())")]
    [TestCase("prompt('name?', Symbol())")]
    [TestCase("matchMedia(Symbol())")]
    [TestCase("getComputedStyle(document.body, Symbol())")]
    [TestCase("history.pushState(null, '', Symbol())")]
    [TestCase("CSS.supports(Symbol())")]
    [TestCase("CSS.escape(Symbol())")]
    [TestCase("Document.parseHTMLUnsafe(Symbol())")]
    [TestCase("DOMRect.fromRect({ x: Symbol() })", "number")]
    [TestCase("new DOMMatrix().translate(Symbol())", "number")]
    [TestCase("document.createElement(Symbol())")]
    public async Task ABrowserFunctionsOwnErrorKeepsItsMessage(string call, string target = "string")
    {
        await using var browser = new Browser(new BrowserOptions().ConfigureEngine(options => options.CatchClrExceptions()));
        var page = await browser.NewPageAsync();

        (await CaughtError(page, call)).Should().Be($"true,TypeError,Cannot convert a Symbol value to a {target}");
    }

    [TestCase("alert('really?')")]
    [TestCase("confirm('really?')")]
    [TestCase("prompt('name?')")]
    public async Task AnErrorOfADialogHandlerStaysHidden(string call)
    {
        await using var browser = new Browser(new BrowserOptions().ConfigureEngine(options => options.CatchClrExceptions()));
        var page = await browser.NewPageAsync();
        page.DialogOpened += (_, _) => TypeConverter.ToNumber(GlobalSymbolRegistry.Iterator);

        (await CaughtError(page, call)).Should().Be("true,TypeError,A host operation failed.");
    }
}
