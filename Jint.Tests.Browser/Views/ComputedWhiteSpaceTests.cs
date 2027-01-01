#nullable enable

namespace Jint.Tests.Browser.Views;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The computed <c>white-space</c> and its longhands: each follows from the other, whichever was declared
/// (https://drafts.csswg.org/css-text-4/#white-space-property).
/// </summary>
public sealed class ComputedWhiteSpaceTests
{
    [TestCase("<p id=t>", "normal|collapse|wrap")]
    [TestCase("<pre id=t>", "pre|preserve|nowrap")]
    [TestCase("<textarea id=t>", "pre-wrap|preserve|wrap")]
    [TestCase("<nobr id=t>", "nowrap|collapse|nowrap")]
    [TestCase("<p id=t style='white-space:preserve nowrap'>", "pre|preserve|nowrap")]
    [TestCase("<p id=t style='text-wrap-mode:nowrap'>", "nowrap|collapse|nowrap")]
    [TestCase("<p id=t style='white-space-collapse:preserve-breaks'>", "pre-line|preserve-breaks|wrap")]
    [TestCase("<pre><b id=t>", "pre|preserve|nowrap")]
    [TestCase("<pre><b id=t style='text-wrap-mode:wrap'>", "pre-wrap|preserve|wrap")]
    [TestCase("<div style='--w:preserve nowrap'><b id=t style='white-space:var(--w)'>", "pre|preserve|nowrap")]
    [TestCase("<pre><b id=t style='white-space:var(--none)'>", "pre|preserve|nowrap")]
    public async Task TheShorthandAndItsLonghandsAgree(string markup, string expected)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html>" + markup + "text");
        (await page.EvaluateAsync<string>(
            "(s => [s.whiteSpace, s.whiteSpaceCollapse, s.textWrapMode].join('|'))(getComputedStyle(document.getElementById('t')))"))
            .Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }
}
