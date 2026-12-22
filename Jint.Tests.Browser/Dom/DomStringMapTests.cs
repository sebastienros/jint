namespace Jint.Tests.Browser.Dom;

/// <summary>
/// Conformance and edge-case tests for <c>HTMLElement.dataset</c> (<c>DOMStringMap</c>) span-based
/// zero-allocation reads, hyphen/case rules, long camelCase attributes, and namespace isolation.
/// </summary>
public sealed class DomStringMapTests
{
    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dom.html#concept-domstringmap-pairs — verifies lowercase,
    /// camelCase, empty-name (<c>data-</c>), hyphen-digit (<c>data-foo-1</c>), trailing-hyphen (<c>data-foo-</c>),
    /// long (&gt;128 character) camelCase attributes, refused read names, and namespace isolation.
    /// </summary>
    [Test]
    public async Task DatasetReadsHandleAllEdgeCasesAndIgnoreNamespacedAttributes()
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            "<!doctype html><div id='t' data-='' data-plain='ok' data-user-id='42' data-foo-1='digit' data-trailing-='end'></div>");

        var summary = await page.EvaluateAsync<string>("""
            (() => {
                const el = document.getElementById('t');
                const ds = el.dataset;
                const sameIdentity = ds === el.dataset;

                // Long camelCase property (> 128 chars after expansion) exercises the heap fallback buffer.
                const longSuffix = 'A'.repeat(80);
                const longAttr = 'data-' + '-a'.repeat(80);
                el.setAttribute(longAttr, 'long-ok');

                // Namespaced attribute with localName "data-ns" must NOT appear in DOMStringMap,
                // which only projects attributes in no namespace.
                el.setAttributeNS('http://example.com/ns', 'data-ns', 'hidden-ns');

                return [
                    sameIdentity,
                    ds[''],
                    ds.plain,
                    ds.userId,
                    ds['foo-1'],
                    ds['trailing-'],
                    ds['user-id'] === undefined,
                    ds['bad=name'] === undefined,
                    ds['bad name'] === undefined,
                    ds[longSuffix],
                    ds.ns === undefined,
                    Object.keys(ds).includes('ns')
                ].join('|');
            })()
            """);

        summary.Should().Be("true||ok|42|digit|end|true|true|true|long-ok|true|false");
    }
}
