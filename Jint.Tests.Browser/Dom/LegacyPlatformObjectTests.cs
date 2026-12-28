namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The internal methods of https://webidl.spec.whatwg.org/#js-legacy-platform-objects that no index and no name of a
/// particular interface decides: <c>[[PreventExtensions]]</c>, and <c>[[DefineOwnProperty]]</c> and <c>[[Set]]</c> with a
/// named setter, which only <c>dataset</c> has here.
/// </summary>
public sealed class LegacyPlatformObjectTests
{
    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-preventextensions, for the objects that share no base class with
    /// the DOM collections. <c>FormNamedPropertyTests</c> has those.
    /// </summary>
    [TestCase("document.body.dataset", TestName = "DOMStringMap refuses to be closed")]
    [TestCase("document.querySelector('input').files", TestName = "FileList refuses to be closed")]
    [TestCase("new DataTransfer().items", TestName = "DataTransferItemList refuses to be closed")]
    [TestCase("new TouchEvent('touchstart').touches", TestName = "TouchList refuses to be closed")]
    [TestCase("document.querySelector('g').transform.baseVal", TestName = "SVGTransformList refuses to be closed")]
    [TestCase("document.styleSheetSets", TestName = "DOMStringList refuses to be closed")]
    public async Task TheObjectStaysExtensible(string target)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <!doctype html><style>p { color: red }</style><body data-a=1><input type=file><svg><g transform="scale(2)"></g></svg>
            """);

        (await page.EvaluateAsync<string>($$"""
            (() => {
                const target = {{target}};
                const attempt = name => { try { Object[name](target); return 'done'; } catch (e) { return e.name; } };
                const symbol = Symbol();
                target[symbol] = 1;
                const keys = Reflect.ownKeys(target).length;
                return [
                    attempt('preventExtensions'), attempt('seal'), attempt('freeze'),
                    Reflect.preventExtensions(target), Object.isExtensible(target), Object.isFrozen(target),
                    Object.getOwnPropertyDescriptor(target, symbol).writable, Reflect.ownKeys(target).length === keys,
                ].join();
            })()
            """)).Should().Be("TypeError,TypeError,TypeError,false,true,false,true,true");
    }

    /// <summary>
    /// <c>Object.freeze</c> asks <c>[[PreventExtensions]]</c> first and stops at its refusal. Without it, freeze would define
    /// each name with <c>{ configurable: false, writable: false }</c>, and the named setter would write <c>undefined</c>
    /// into each attribute.
    /// </summary>
    [TestCase("freeze")]
    [TestCase("seal")]
    [TestCase("preventExtensions")]
    public void ClosingADatasetKeepsTheAttributes(string method)
    {
        using var dom = CreateDataset();
        dom.Execute("data.second = 2;");

        dom.Text($"attempt(() => Object.{method}(data))").Should().Be("TypeError");

        dom.Text("attributes()").Should().Be("data-late=1 data-second=2");
        dom.Text("data.late = 'x'; data.third = 3; delete data.second; attributes()").Should().Be("data-late=x data-third=3");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty, step 2.2.2: a define with a value is a
    /// call of the named setter, for a name that is there and for one that is not.
    /// </summary>
    [TestCase("Object.defineProperty(data, 'late', { value: 'x' })", "data-late=x")]
    [TestCase("Object.defineProperty(data, 'lateName', { value: 5 })", "data-late=1 data-late-name=5")]
    [TestCase("Object.defineProperty(data, 'late', { value: 'x', writable: false, enumerable: false, configurable: false })", "data-late=x")]
    [TestCase("Object.defineProperty(data, 'late', { writable: true })", "data-late=undefined")]
    [TestCase("Object.defineProperty(data, '0', { value: 'x' })", "data-late=1 data-0=x")]
    [TestCase("Object.defineProperty(data, 'toString', { value: 'x' })", "data-late=1 data-to-string=x")]
    [TestCase("Object.defineProperties(data, { a: { value: 1 }, b: { value: 2 } })", "data-late=1 data-a=1 data-b=2")]
    [TestCase("Reflect.set({}, 'late', 'x', data)", "data-late=x")]
    [TestCase("Reflect.set({}, 'other', 'x', data)", "data-late=1 data-other=x")]
    public void ADefineOnADatasetWritesTheAttribute(string define, string expected)
    {
        using var dom = CreateDataset();

        dom.Execute(define);

        dom.Text("attributes()").Should().Be(expected);
        dom.Bool("Object.getOwnPropertyNames(data).every(name => { var d = Object.getOwnPropertyDescriptor(data, name); return d.writable && d.enumerable && d.configurable; })")
            .Should().BeTrue("the attributes of a descriptor are not stored");
        dom.Bool("Reflect.defineProperty(data, 'late', { value: 'again' }) && data.late === 'again'").Should().BeTrue();
    }

    /// <summary>
    /// Step 2.2.2.1 refuses what is not a data descriptor. The setter throws for a name that no attribute can have
    /// (https://html.spec.whatwg.org/multipage/dom.html#dom-domstringmap-setitem).
    /// </summary>
    [TestCase("'late', { get() { return 1; } }", "TypeError")]
    [TestCase("'other', { set(value) { } }", "TypeError")]
    [TestCase("'late', { enumerable: false }", "TypeError")]
    [TestCase("'other', { }", "TypeError")]
    [TestCase("'other-name', { value: 1 }", "SyntaxError")]
    [TestCase("'other name', { value: 1 }", "InvalidCharacterError")]
    [TestCase("'other', { value: { toString() { throw new RangeError(); } } }", "RangeError")]
    public void ARefusedDefineOnADatasetChangesNothing(string arguments, string error)
    {
        using var dom = CreateDataset();

        dom.Text($"attempt(() => Object.defineProperty(data, {arguments}))").Should().Be(error);

        dom.Text("[attributes(), Reflect.ownKeys(data).join()].join('|')").Should().Be("data-late=1|late");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-set, step 2: for another receiver the names are ignored, so
    /// the assignment goes on to what the prototypes have, whether or not an attribute carries the name.
    /// </summary>
    [TestCase("late")]
    [TestCase("other")]
    public void AnAssignmentThroughAnInheritingObjectLooksPastTheNames(string name)
    {
        using var dom = CreateDataset();
        dom.Execute($$"""
            'use strict';
            var child = Object.create(data), other = {}, calls = [];
            var define = descriptor => Object.defineProperty(DOMStringMap.prototype, '{{name}}', { configurable: true, ...descriptor });
            var assign = () => { child.{{name}} = 'x'; };
            """);

        // Nothing there: the property is made on the receiver.
        dom.Text($"assign(); Reflect.set(data, '{name}', 'y', other); [child.{name}, other.{name}, delete child.{name}, delete other.{name}].join()")
            .Should().Be("x,y,true,true");

        dom.Execute("define({ set(value) { calls.push(this === child ? 'child' : 'other', value); } });");
        dom.Text($"assign(); Reflect.set(data, '{name}', 'y', other); calls.join()").Should().Be("child,x,other,y");

        dom.Execute("define({ value: 'inherited', writable: false });");
        dom.Text($"[attempt(assign), Reflect.set(data, '{name}', 'y', other)].join()").Should().Be("TypeError,false");

        dom.Execute("define({ get() { return 'inherited'; } });");
        dom.Text($"[attempt(assign), Reflect.set(data, '{name}', 'y', other)].join()").Should().Be("TypeError,false");

        dom.Text("[Reflect.ownKeys(child).length, Reflect.ownKeys(other).length, attributes()].join('|')").Should().Be("0|0|data-late=1");

        // Step 1: the dataset itself has the setter of the interface, which comes before all of them.
        dom.Text($"data.{name} = 'z'; div.getAttribute('data-{name}')").Should().Be("z");
    }

    /// <summary>A symbol is no name, so the algorithm leaves it to the ordinary object.</summary>
    [Test]
    public void ASymbolOnADatasetIsAnOrdinaryProperty()
    {
        using var dom = CreateDataset();
        dom.Execute("var symbol = Symbol(); Object.defineProperty(data, symbol, { get: () => 7, configurable: true });");

        dom.Text("[data[symbol], attributes(), delete data[symbol], symbol in data].join('|')").Should().Be("7|data-late=1|true|false");
    }

    private static DomTestFixture CreateDataset()
    {
        var dom = DomTestFixture.Create("<div data-late=1></div>");
        dom.Execute("""
            var div = document.querySelector('div'), data = div.dataset;
            var attributes = () => Array.from(div.attributes, a => a.name + '=' + a.value).join(' ');
            var attempt = action => { try { action(); return 'done'; } catch (e) { return e.name; } };
            """);
        return dom;
    }
}
