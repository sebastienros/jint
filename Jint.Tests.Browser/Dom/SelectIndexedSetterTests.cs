namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The writes HTML gives a select and its options collection beside <c>add</c> and <c>remove</c>: an index, <c>length</c>,
/// and the lookups that go with them. https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element and
/// https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#htmloptionscollection
/// </summary>
/// <remarks>Each case runs on both objects, because HTML makes the select a mirror of its collection.</remarks>
[TestFixture("select")]
[TestFixture("select.options")]
public sealed class SelectIndexedSetterTests(string target)
{
    private DomTestFixture Create(string html = "<select id=s><option id=a>A</option><option id=b>B</option></select>")
    {
        var dom = DomTestFixture.Create(html);
        dom.Execute($$"""
            var select = document.getElementById('s'), target = {{target}};
            var option = id => { var o = document.createElement('option'); o.id = id; return o; };
            var ids = () => Array.from(select.options, o => o.id || '-').join();
            var attempt = action => { try { return String(action()); } catch (e) { return e.name; } };
            """);
        return dom;
    }

    [TestCase("target[0] = option('n')", "n,b")]
    [TestCase("target[1] = option('n')", "a,n")]
    [TestCase("target[2] = option('n')", "a,b,n")]
    [TestCase("target[4] = option('n')", "a,b,-,-,n")]
    [TestCase("target[0] = null", "b")]
    [TestCase("target[0] = undefined", "b")]
    [TestCase("target[5] = null", "a,b")]
    [TestCase("target[0] = target[1]", "b")]
    [TestCase("target['01'] = option('n')", "a,b")]
    [TestCase("target[-1] = option('n')", "a,b")]
    [TestCase("target.length = 1", "a")]
    [TestCase("target.length = 0", "")]
    [TestCase("target.length = 4", "a,b,-,-")]
    [TestCase("target.length = 2", "a,b")]
    [TestCase("target.length = '1'", "a")]
    [TestCase("target.length = 100001", "a,b")]
    [TestCase("target.length = -1", "a,b")]
    public void AWriteChangesTheOptions(string write, string expected)
    {
        using var dom = Create();

        dom.Text($"attempt(() => {{ 'use strict'; {write}; return ids(); }})").Should().Be(expected);
        dom.Text("[target.length, select.options.length, select.children.length].join()")
            .Should().Be(string.Join(",", Enumerable.Repeat(expected.Length == 0 ? 0 : expected.Split(',').Length, 3)));
    }

    /// <summary>
    /// HTML limits <c>length</c> to 100,000 and says nothing about an index, so one assignment could ask for four billion
    /// options. An index that is past the end and is 100,000 or more is ignored, as in Chromium and WebKit. Firefox accepts
    /// 100,000 and throws above it.
    /// </summary>
    [TestCase("4294967294", 2)]
    [TestCase("100000", 2)]
    [TestCase("99999", 100000)]
    public void AnIndexFarBeyondTheEndIsIgnored(string index, int expected)
    {
        using var dom = Create();

        dom.Execute($"target[{index}] = option('n')");
        dom.Number("target.length").Should().Be(expected);
    }

    [TestCase("document.createElement('div')")]
    [TestCase("document.createElement('optgroup')")]
    [TestCase("{}")]
    [TestCase("'text'")]
    [TestCase("0")]
    public void AnythingButAnOptionIsRefused(string value)
    {
        using var dom = Create();

        dom.Text($"attempt(() => target[0] = {value})").Should().Be("TypeError");
        dom.Text($"attempt(() => target[7] = {value})").Should().Be("TypeError");
        dom.Text("ids()").Should().Be("a,b");
    }

    /// <summary>A replaced option leaves its group's place to the new one, and a removed one leaves the group.</summary>
    [Test]
    public void AnOptionInAGroupIsReplacedInTheGroup()
    {
        using var dom = Create("<select id=s><optgroup id=g><option id=a><option id=b></optgroup></select>");

        dom.Execute("target[1] = option('n'); target[2] = option('m');");
        dom.Text("[ids(), select.options[1].parentNode.id, select.options[2].parentNode.id].join()").Should().Be("a,n,m,g,s");
        dom.Execute("target.length = 0");
        dom.Text("[select.children.length, document.getElementById('g').childElementCount].join()").Should().Be("1,0");
    }

    /// <summary>https://webidl.spec.whatwg.org/#LegacyPlatformObjectGetOwnProperty, step 1.2.7</summary>
    [Test]
    public void AnIndexIsWritable()
    {
        using var dom = Create();

        dom.Text("var d = Object.getOwnPropertyDescriptor(target, '0'); [d.value.id, d.writable, d.enumerable, d.configurable].join()")
            .Should().Be("a,true,true,true");
        dom.Text("String(Object.getOwnPropertyDescriptor(target, '2'))").Should().Be("undefined");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty, step 1: a data descriptor runs the setter
    /// with its value, whatever its attributes say, and everything else is refused.
    /// </summary>
    [TestCase("{ value: option('n') }", "true,n,b")]
    [TestCase("{ value: option('n'), writable: false, enumerable: false, configurable: false }", "true,n,b")]
    [TestCase("{ value: null }", "true,b")]
    [TestCase("{ writable: true }", "true,b")]
    [TestCase("{ get() {} }", "false,a,b")]
    [TestCase("{ set(v) {} }", "false,a,b")]
    [TestCase("{ enumerable: true }", "false,a,b")]
    [TestCase("{}", "false,a,b")]
    [TestCase("{ value: 1 }", "TypeError,a,b")]
    public void ADefineRunsTheSetter(string descriptor, string expected)
    {
        using var dom = Create();

        dom.Text($"[attempt(() => Reflect.defineProperty(target, '0', {descriptor})), ids()].join()").Should().Be(expected);
        dom.Text("Object.keys(target).join()").Should().Be(string.Join(",", Enumerable.Range(0, expected.Split(',').Length - 1)));
    }

    /// <summary>https://webidl.spec.whatwg.org/#legacy-platform-object-delete, step 1</summary>
    [Test]
    public void ADeleteTouchesNoOption()
    {
        using var dom = Create();

        dom.Text("[Reflect.deleteProperty(target, '0'), Reflect.deleteProperty(target, '2'), ids()].join()").Should().Be("false,true,a,b");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-set, step 1 asks for the receiver to be the object itself. An
    /// object that inherits from it gets a property of its own instead.
    /// </summary>
    [Test]
    public void AnInheritingObjectGetsItsOwnProperty()
    {
        using var dom = Create();

        dom.Execute("var o = Object.create(target); o[0] = 'x'; o[5] = 'y';");
        dom.Text("[Object.keys(o), o[0], o[5], ids()].join()").Should().Be("0,5,x,y,a,b");
    }

    [Test]
    public void TheLookupsAnswerAnOptionOrNull()
    {
        using var dom = Create("<select id=s><option id=a><option name=b><option id=b></select>");

        dom.Text("[target.item(0).id, target.item(3), target.namedItem('a').id, target.namedItem('b').getAttribute('name'), target.namedItem('c'), target.namedItem('')].map(String).join()")
            .Should().Be("a,null,a,b,null,null");
        dom.Text("attempt(() => target.namedItem())").Should().Be("TypeError");
    }

    [Test]
    public void TheArrayMethodsWriteThroughTheSetter()
    {
        using var dom = Create();

        dom.Text("[Array.prototype.push.call(target, option('n')), ids()].join()").Should().Be("3,a,b,n");
        dom.Text("[attempt(() => Array.prototype.pop.call(target)), ids()].join()").Should().Be("TypeError,a,b,n",
            "an index has no deleter, so pop is refused before it changes the length");
    }

    /// <summary>
    /// A write is a DOM mutation like any other: an element in the new option learns that it is connected, also in a shadow
    /// tree that was there before the first definition.
    /// </summary>
    [TestCase("target[0] = added")]
    [TestCase("target[2] = added")]
    [TestCase("target.add(added)")]
    public async Task ACustomElementInTheOptionReacts(string write)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id=h></div>");

        (await page.EvaluateAsync<string>($$"""
            (() => {
                const root = document.getElementById('h').attachShadow({ mode: 'open' });
                root.innerHTML = '<select><option><option></select>';
                const select = root.querySelector('select'), target = {{target}}, log = [];
                customElements.define('x-a', class extends HTMLElement {
                    connectedCallback() { log.push('in'); }
                    disconnectedCallback() { log.push('out'); }
                });
                const added = document.createElement('option');
                added.appendChild(document.createElement('x-a'));
                {{write}};
                log.push('written');
                target.length = 0;
                return log.join();
            })()
            """)).Should().Be("in,written,out");
        page.Errors.Should().BeEmpty();
    }
}
