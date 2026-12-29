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

    /// <summary>
    /// An index is a name too. The frame at that index comes first, because HTML has the indexed properties on the
    /// <c>WindowProxy</c>: https://html.spec.whatwg.org/multipage/nav-history-apis.html#windowproxy-getownproperty
    /// </summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task AnElementWhoseIdIsAnIndexIsAnsweredWhereNoFrameIs(string window)
    {
        (await Evaluate(window, """
            const body = w.document.body, seen = [];
            const has = index => [w[index] !== undefined, w[String(index)] === w[index], index in w, index in names, Object.hasOwn(names, index)].join('/');
            body.innerHTML = '<div id=0></div><form name=1></form><div id=2></div><div id=2></div>';
            seen.push(w[0] === element('0'), w[1] === w.document.forms[0], w[2] instanceof w.HTMLCollection && w[2].length, has(0), has(3));
            // Fewer frames than the index, then as many.
            body.append(w.document.createElement('iframe'));
            const frame = w.document.querySelector('iframe');
            seen.push(w[0] === frame.contentWindow, w[1] === w.document.forms[0], has(0), has(1));
            body.append(w.document.createElement('iframe'));
            seen.push(w[1] === w.document.querySelectorAll('iframe')[1].contentWindow);
            for (const each of w.document.querySelectorAll('iframe')) each.remove();
            seen.push(w[0] === element('0'), w[1] === w.document.forms[0]);
            // A prototype hides the name and not the frame.
            w.EventTarget.prototype[0] = 'hidden';
            seen.push(w[0], Object.hasOwn(names, 0));
            body.append(frame);
            seen.push(w[0] === frame.contentWindow);
            delete w.EventTarget.prototype[0];
            return seen.join();
            """)).Should().Be("true,true,2,true/true/true/true/true,false/true/false/false/false,"
                + "true,true,true/true/true/true/true,true/true/true/true/true,true,true,true,hidden,false,true");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-window-nameditem: several elements of one name are a
    /// live collection in tree order, whether they have it in their <c>id</c> or their <c>name</c>.
    /// </summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task ANameThatSeveralElementsShareAnswersALiveCollection(string window)
    {
        (await Evaluate(window, """
            const body = w.document.body, seen = [];
            const list = value => value instanceof w.HTMLCollection ? [...value].map(e => e.getAttribute('class')).join('') : value?.getAttribute('class');
            body.innerHTML = '<img class=a name=x><p class=b id=x></p><form class=c name=x id=y></form><svg class=d id=x></svg><p class=e name=x></p><p class=f id=y></p>';
            const x = w.x;
            seen.push(list(x), w.x === x, names.x === x, Object.getOwnPropertyDescriptor(names, 'x').value === x, list(w.y), w.y === x);
            body.prepend(Object.assign(w.document.createElement('p'), { id: 'x', className: 'g' }));
            seen.push(list(x), w.x === x);
            w.document.querySelector('.c').name = '';
            for (const each of ['.a', '.b', '.g']) w.document.querySelector(each).remove();
            // One element is left, so the name answers it, and the collection that script holds goes on.
            seen.push(w.x === element('x'), list(x), x.length, list(w.y));
            element('x').remove();
            seen.push('x' in w, w.x, x.length);
            // One element that has the name twice does not share it.
            body.innerHTML = '<form class=h id=z name=z></form>';
            seen.push(list(w.z), w.z === w.document.forms[0]);
            return seen.join();
            """)).Should().Be("abcd,true,true,true,cf,false,gabcd,true,true,d,1,cf,false,,0,h,true");
    }

    /// <summary>The first frame of a name comes before the elements that have it, wherever they stand.</summary>
    [TestCase("window")]
    [TestCase("frames[0]")]
    public async Task AFrameComesBeforeTheElementsOfItsName(string window)
    {
        (await Evaluate(window, """
            const seen = [];
            w.document.body.innerHTML = '<div id=x></div><form name=x></form><iframe id=y name=x></iframe><iframe name=x></iframe><iframe id=z></iframe>';
            const [first, second, third] = w.document.querySelectorAll('iframe');
            seen.push(w.x === first.contentWindow, w.y === first, w.z === third);
            // The attribute named the frame when it got its window. Only the window can take another name now.
            first.name = 'y';
            seen.push(w.x === first.contentWindow, w.y === first);
            first.contentWindow.name = 'y';
            seen.push(w.x === second.contentWindow, w.y === first.contentWindow);
            second.remove();
            seen.push(w.x instanceof w.HTMLCollection && w.x.length);
            return seen.join();
            """)).Should().Be("true,true,true,true,true,true,true,2");
    }

    /// <summary>
    /// Random changes, each followed by a read of every name of the window and of the document, compared with a walk in script.
    /// Which reads need a walk of their own depends on what the document has learned from the changes before.
    /// </summary>
    [Test]
    public async Task EachNameAnswersWhatAWalkOfTheDocumentFinds([Range(1, 6)] int seed)
    {
        (await Evaluate("window", $$"""
            let state = {{seed}} * 7919;
            const random = n => (state = (state * 48271) % 2147483647) % n;
            const pick = list => list[random(list.length)];
            const values = ['p', 'q', 'r'];
            document.body.innerHTML = '<main></main><section></section><div></div>';
            const shadow = document.querySelector('div').attachShadow({ mode: 'open' });
            const other = document.implementation.createHTMLDocument();
            const inside = [...document.querySelectorAll('main, section')];
            const places = [...inside, ...inside, ...inside, shadow, document.createElement('div'), other.body];
            const nodes = ['form', 'form', 'img', 'img', 'embed', 'object', 'iframe', 'frame', 'div', 'div', 'a'].map(k => document.createElement(k));
            const attribute = (e, n) => e.getAttribute(n) ?? '';
            const kind = (e, ...kinds) => kinds.includes(e.localName);
            const walk = () => [...document.querySelectorAll('*')];
            const settle = (list, last) => list.length > 1 ? list : list[0] ?? last;
            // A window has the name that its frame had when it got the window, until script gives it another one.
            const names = new Map();
            const nameOf = frame => {
                const window = frame.contentWindow;
                if (window && !names.has(window)) names.set(window, attribute(frame, 'name'));
                return names.get(window);
            };
            const ofWindow = (elements, name) => {
                const frame = elements.filter(e => kind(e, 'iframe', 'frame')).filter(e => nameOf(e) === name)[0];
                return frame?.contentWindow ?? settle(elements.filter(e =>
                    attribute(e, 'id') === name || kind(e, 'form', 'img', 'embed', 'object') && attribute(e, 'name') === name), frame);
            };
            const ofDocument = (elements, name) => {
                const found = settle(elements.filter(e => kind(e, 'form', 'img', 'embed', 'object', 'iframe') && attribute(e, 'name') === name
                    || attribute(e, 'id') === name && (kind(e, 'object') || kind(e, 'img') && attribute(e, 'name') !== '')));
                return found?.localName === 'iframe' ? found.contentWindow ?? found : found;
            };
            const same = (actual, expected) => Array.isArray(expected)
                ? actual instanceof HTMLCollection && actual.length === expected.length && expected.every((e, i) => actual[i] === e)
                : actual === expected;
            const changes = {
                move: () => { const place = pick(places); place.insertBefore(pick(nodes), pick([null, place.firstChild])); },
                remove: () => pick(nodes).remove(),
                replace: () => { const old = pick(nodes), now = pick(nodes); if (old !== now) old.replaceWith(now); },
                empty: () => { if (random(5) === 0) pick(places).replaceChildren(); },
                id: () => pick(nodes).setAttribute('id', pick(values)),
                name: () => pick(nodes).setAttribute('name', pick(values)),
                both: () => { const e = pick(nodes), v = pick(values); e.setAttribute('id', v); e.setAttribute('name', v); },
                clear: () => pick(nodes).removeAttribute(pick(['id', 'name'])),
                rename: () => {
                    for (const frame of nodes) if (frame.contentWindow) { names.set(frame.contentWindow, frame.contentWindow.name = pick(values)); break; }
                },
                none: () => document.body.append(document.createElement('p')),
            };
            const answers = { none: 0, one: 0, several: 0 };
            for (let step = 0; step < 400; step++) {
                const change = pick(Object.keys(changes));
                changes[change]();
                const elements = walk();
                for (const name of values) {
                    const expected = ofWindow(elements, name);
                    if (!same(window[name], expected)) return `window.${name} after step ${step}, ${change}`;
                    if (name in window !== (expected !== undefined)) return `${name} in window after step ${step}, ${change}`;
                    if (!same(document[name], ofDocument(elements, name))) return `document.${name} after step ${step}, ${change}`;
                    answers[expected === undefined ? 'none' : Array.isArray(expected) ? 'several' : 'one']++;
                }
            }
            return Object.values(answers).every(n => n > 50) ? 'all' : JSON.stringify(answers);
            """)).Should().Be("all");
    }

    /// <summary>
    /// The <c>name</c> of four kinds of element names the window, beside that of a frame. HTML had <c>a</c> and <c>area</c>
    /// among them until whatwg/html commit 9c20952, and <c>frameset</c> until 8f4e97a; Chromium, Firefox and WebKit answer the
    /// same four.
    /// </summary>
    [TestCase("embed", "element")]
    [TestCase("form", "element")]
    [TestCase("img", "element")]
    [TestCase("object", "element")]
    [TestCase("iframe", "window")]
    [TestCase("frame", "window")]
    [TestCase("a", "nothing")]
    [TestCase("area", "nothing")]
    [TestCase("frameset", "nothing")]
    [TestCase("input", "nothing")]
    [TestCase("div", "nothing")]
    public async Task TheNameOfAnElementNamesTheWindowByItsKind(string kind, string expected)
    {
        foreach (var window in new[] { "window", "frames[0]" })
        {
            (await Evaluate(window, $$"""
                const seen = [];
                const what = (value, made) => value === undefined ? 'nothing' : value === made ? 'element' : value === made.contentWindow ? 'window' : 'other';
                // Asked for before it exists, then by its name, and by its id, which any element can have.
                seen.push(w.late, 'late' in w);
                const made = w.document.createElement('{{kind}}');
                made.setAttribute('name', 'late');
                made.id = 'byId';
                w.document.body.append(made);
                seen.push(what(w.late, made), 'late' in w, w.byId === made);
                made.remove();
                seen.push(w.late, w.byId);
                return seen.join();
                """)).Should().Be($",false,{expected},{(expected == "nothing" ? "false" : "true")},true,,", window);
        }
    }

    private static async Task<string?> Evaluate(string window, string body)
    {
        // Each move of a frame loads it again, and the random changes move one often. They are one task, which a busy computer
        // does not finish in the five seconds of the default.
        await using var browser = new Browser(new Jint.Browser.BrowserOptions
        {
            MaxFrameDocuments = 1000,
            MaxTaskDuration = Jint.Tests.TestBudgets.WedgeCeiling,
        });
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
