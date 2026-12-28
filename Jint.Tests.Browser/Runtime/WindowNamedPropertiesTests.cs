#nullable enable

namespace Jint.Tests.Browser.Runtime;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The object behind <c>Window.prototype</c>, https://webidl.spec.whatwg.org/#named-properties-object. The assertions about
/// its internal methods follow <c>webidl/ecmascript-binding/window-named-properties-object.html</c> of the web-platform
/// tests.
/// </summary>
public sealed class WindowNamedPropertiesTests
{
    private const string Page = """
        <!doctype html><div id=a></div><div id=b></div><form name=c></form>
        <iframe srcdoc="<!doctype html><div id=a></div><div id=b></div><form name=c></form><iframe></iframe>"></iframe>
        """;

    // `w` is the window under test: the page's, or the one of its frame, which has a realm of its own.
    private const string Setup = """
        const names = Object.getPrototypeOf(w.Window.prototype);
        const element = id => w.document.getElementById(id);
        const attempt = action => { try { action(); return 'done'; } catch (e) { return e.name; } };
        """;

    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task TheNamesAreAnsweredAndNotListed(string window)
    {
        (await Evaluate(window, """
            const listed = [];
            for (const key in names) listed.push(key);
            const inWindow = [];
            for (const key in w) inWindow.push(key);
            const d = Object.getOwnPropertyDescriptor(names, 'a');
            return [
                listed.join() === Object.keys(w.EventTarget.prototype).join(),
                ['a', 'b', 'c', '0'].some(name => inWindow.includes(name)),
                Object.getOwnPropertyNames(names).length, Object.keys(names).length,
                Reflect.ownKeys(names).length, Reflect.ownKeys(names)[0] === Symbol.toStringTag,
                ['a', 'b', 'c', '0', 'missing', '1'].map(name => [name in names, Object.hasOwn(names, name), names[name] !== undefined].join('/')).join(' '),
                d.value === element('a') && w.a === d.value, d.writable, d.enumerable, d.configurable,
                names.c === w.document.forms[0], names[0] === w.document.querySelector('iframe').contentWindow,
            ].join();
            """)).Should().Be("true,false,0,0,1,true,"
                + "true/true/true true/true/true true/true/true true/true/true false/false/false false/false/false,"
                + "true,true,false,true,true,true");
    }

    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task TheClassStringIsWindowProperties(string window)
    {
        (await Evaluate(window, """
            const { value, writable, enumerable, configurable } = Object.getOwnPropertyDescriptor(names, Symbol.toStringTag);
            return [Object.prototype.toString.call(names), value, writable, enumerable, configurable, Object.prototype.toString.call(w)].join();
            """)).Should().Be("[object WindowProperties],WindowProperties,false,false,true,[object Window]");
    }

    /// <summary>https://webidl.spec.whatwg.org/#named-properties-object-defineownproperty and the methods after it.</summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task NothingIsDefinedDeletedOrClosed(string window)
    {
        (await Evaluate(window, """
            'use strict';
            const problems = [];
            const expect = (what, actual, expected) => { if (actual !== expected) problems.push(what + ': ' + actual); };
            for (const key of ['a', 'c', '0', 'missing', '7', Symbol.toStringTag, Symbol('missing')]) {
                const before = names[key];
                for (const descriptor of [{}, { value: 1 }, { value: 1, writable: true, configurable: true }, { get() { return 1; } }]) {
                    expect('define ' + String(key), Reflect.defineProperty(names, key, descriptor), false);
                    expect('define ' + String(key), attempt(() => Object.defineProperty(names, key, descriptor)), 'TypeError');
                }
                expect('delete ' + String(key), Reflect.deleteProperty(names, key), false);
                expect('delete ' + String(key), attempt(() => { delete names[key]; }), 'TypeError');
                expect('set ' + String(key), Reflect.set(names, key, 1), false);
                expect('set ' + String(key), attempt(() => { names[key] = 1; }), 'TypeError');
                expect('value of ' + String(key), names[key], before);
            }
            expect('prevent', Reflect.preventExtensions(names), false);
            for (const method of ['preventExtensions', 'seal', 'freeze']) expect(method, attempt(() => Object[method](names)), 'TypeError');
            expect('extensible', Object.isExtensible(names), true);
            expect('same prototype', Reflect.setPrototypeOf(names, w.EventTarget.prototype), true);
            for (const prototype of [null, {}, w.Object.prototype]) {
                expect('prototype', Reflect.setPrototypeOf(names, prototype), false);
                expect('prototype', attempt(() => Object.setPrototypeOf(names, prototype)), 'TypeError');
            }
            expect('__proto__', attempt(() => { names.__proto__ = {}; }), 'TypeError');
            expect('prototype', Object.getPrototypeOf(names), w.EventTarget.prototype);
            expect('keys', Reflect.ownKeys(names).length, 1);
            return problems.join('; ');
            """)).Should().BeEmpty();
    }

    /// <summary>
    /// A name is a writable property for whoever inherits it, so an assignment makes a property there, and a name that the
    /// document does not have goes on to what the prototypes have.
    /// </summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task AnAssignmentThroughAnInheritingObjectCreatesThePropertyThere(string window)
    {
        (await Evaluate(window, """
            'use strict';
            const child = Object.create(names), other = {};
            let receiver;
            Object.defineProperty(w.EventTarget.prototype, 'setter', { configurable: true, set() { receiver = this; } });
            Object.defineProperty(w.EventTarget.prototype, 'fixed', { configurable: true, value: 1 });
            child.a = 1;
            child[0] = 2;
            child.setter = 3;
            const seen = [
                child.a, child[0], receiver === child, attempt(() => { child.fixed = 4; }), Reflect.ownKeys(child).join('/'),
                Reflect.set(names, 'a', 5, other), other.a, Reflect.set(names, 'setter', 6, other), receiver === other, Reflect.set(names, 'fixed', 7, other),
                names.a === element('a'),
            ];
            w.a = 8;
            seen.push(w.a, Object.hasOwn(w, 'a'), delete w.a, w.a === element('a'));
            return seen.join();
            """)).Should().Be("1,2,true,TypeError,0/a,true,5,true,true,false,true,8,true,true,true");
    }

    /// <summary>
    /// <c>Window</c> is a <c>[Global]</c> interface, so the prototype of the window, of <c>Window.prototype</c> and of what that
    /// inherits from cannot be replaced: https://webidl.spec.whatwg.org/#interface-prototype-object and
    /// https://webidl.spec.whatwg.org/#platform-object-setprototypeof. So no page gets an object between them, such as a proxy
    /// that would run script for each name this object is asked for.
    /// </summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task NoPrototypeOnTheChainOfTheWindowCanBeReplaced(string window)
    {
        (await Evaluate(window, """
            'use strict';
            const problems = [], chain = [];
            for (let object = w; object; object = Object.getPrototypeOf(object)) chain.push(object);
            for (const object of chain) {
                const current = Object.getPrototypeOf(object), what = Object.prototype.toString.call(object);
                for (const other of [{}, new Proxy(w.Object.prototype, {}), w.Array.prototype, Object.create(current)]) {
                    if (Reflect.setPrototypeOf(object, other)) { problems.push(what); break; }
                    if (attempt(() => Object.setPrototypeOf(object, other)) !== 'TypeError') problems.push(what + ' does not throw');
                    if (attempt(() => { object.__proto__ = other; }) !== 'TypeError') problems.push(what + '.__proto__ does not throw');
                }
                if (!Reflect.setPrototypeOf(object, current) || Object.setPrototypeOf(object, current) !== object) problems.push(what + ' refuses its own');
                if (Object.getPrototypeOf(object) !== current) problems.push(what + ' has changed');
            }
            // An interface that no global inherits from is an ordinary object.
            if (!Reflect.setPrototypeOf(w.Node.prototype, {})) problems.push('Node.prototype is fixed');
            return chain.length + ':' + problems.join('; ');
            """)).Should().Be("5:");
    }

    private static async Task<string?> Evaluate(string window, string body)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page);

        // The setup stands before the body in a function of its own, so that the body can be strict.
        var result = await page.EvaluateAsync<string>($$"""
            (() => {
                const w = {{window}};
                {{Setup}}
                return (() => { {{body}} })();
            })()
            """);
        page.Errors.Should().BeEmpty();
        return result;
    }
}
