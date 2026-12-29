using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// A listener at the end of the page's load that reaches a limit. It ends that event, and the document still loads, as it does
/// after a script that reaches one.
/// </summary>
public sealed class LoadListenerBudgetTests
{
    [TestCase("document.addEventListener('readystatechange', () => { while (document.readyState === 'interactive') {} })")]
    [TestCase("document.addEventListener('readystatechange', () => { while (document.readyState === 'complete') {} })")]
    [TestCase("document.addEventListener('DOMContentLoaded', () => { while (true) {} })")]
    [TestCase("document.addEventListener('focusin', () => { while (true) {} })")]
    [TestCase("addEventListener('load', () => { while (true) {} })")]
    [TestCase("addEventListener('pageshow', () => { while (true) {} })")]
    public async Task ALimitInAListenerDoesNotEndTheLoad(string listener)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/", $$"""
                    <!doctype html><script>
                        const heard = [];
                        document.addEventListener('readystatechange', () => heard.push(document.readyState));
                        document.addEventListener('DOMContentLoaded', () => heard.push('DOMContentLoaded'));
                        addEventListener('load', () => heard.push('load'));
                        addEventListener('pageshow', () => heard.push('pageshow'));
                        {{listener}};
                    </script><input autofocus>
                    """),
            configureBrowser: options => options.MaxTaskDuration = TimeSpan.FromMilliseconds(100));

        var response = await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);

        response!.Status.Should().Be(200);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("interactive,DOMContentLoaded,complete,load,pageshow");
        fixture.Page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
    }
}
