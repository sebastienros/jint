#nullable enable

using Jint.Native;
using Jint.Native.Iterator;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A consumer that steps a Map, Set, string or typed-array iterator natively takes the value without the result object
/// the built-in <c>next</c> would answer (<see cref="IteratorInstance.TryStepValue"/>). Nothing else about the step may
/// differ from a call to that <c>next</c>, so every case here runs through each consumer and through a <c>next</c> loop
/// as the control, and all of them have to answer the same: a collection that changes under the walk
/// (https://tc39.es/ecma262/#sec-createmapiterator, https://tc39.es/ecma262/#sec-createsetiterator), a typed array whose
/// buffer is resized or detached (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next), an iterator that has
/// already ended, and one that was left early.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class NativeIteratorStepTests
{
    /// <summary>
    /// Each walker takes every value of an iterable, puts it in <c>out</c>, and calls <c>visit</c> with it before it takes
    /// the next one. A spread runs no script between two steps, so that walker takes the first value with <c>next</c> and
    /// spreads the rest: a case changes its collection at the first value only.
    /// </summary>
    private const string Harness = """
        const walkers = {
            next: function (source, visit, out) {
                const it = source[Symbol.iterator]();
                for (let r = it.next(); !r.done; r = it.next()) { out.push(r.value); visit(r.value); }
            },
            forOf: function (source, visit, out) {
                for (const x of source) { out.push(x); visit(x); }
            },
            forOfInGenerator: function (source, visit, out) {
                for (const x of (function* () { for (const y of source) { yield y; } })()) { out.push(x); visit(x); }
            },
            spread: function (source, visit, out) {
                const it = source[Symbol.iterator]();
                const first = it.next().value;
                out.push(first);
                visit(first);
                out.push(...it);
            },
            from: function (source, visit, out) {
                Array.from(source, function (x) { out.push(x); visit(x); });
            },
            pattern: function (source, visit, out) {
                const sink = { set v(x) { if (x !== undefined) { out.push(x); visit(x); } } };
                [sink.v, sink.v, sink.v, sink.v, sink.v, sink.v, sink.v, sink.v] = source;
            },
            patternRest: function (source, visit, out) {
                const sink = { set first(x) { out.push(x); visit(x); }, set rest(x) { out.push(...x); } };
                [sink.first, ...sink.rest] = source;
            },
            suspendedPattern: function (source, visit, out) {
                const sink = { set first(x) { out.push(x); visit(x); }, set rest(x) { out.push(...x); } };
                const run = (function* () { [(yield, sink).first, ...(yield, sink).rest] = source; })();
                while (!run.next().done) { }
            },
            helper: function (source, visit, out) {
                source[Symbol.iterator]().forEach(function (x) { out.push(x); visit(x); });
            },
            toArray: function (source, visit, out) {
                const it = source[Symbol.iterator]();
                const first = it.next().value;
                out.push(first);
                visit(first);
                out.push(...it.toArray());
            },
            flatMap: function (source, visit, out) {
                for (const x of [0].values().flatMap(function () { return Object(source); })) { out.push(x); visit(x); }
            },
            concat: function (source, visit, out) {
                for (const x of Iterator.concat(Object(source))) { out.push(x); visit(x); }
            },
            zip: function (source, visit, out) {
                for (const [x] of Iterator.zip([Object(source)])) { out.push(x); visit(x); }
            }
        };

        function show(x) { return Array.isArray(x) ? x.join(':') : String(x); }

        function walk(name, source, change) {
            const out = [];
            let changed = false;
            let end = '';
            try { walkers[name](source, function () { if (!changed) { changed = true; change(); } }, out); }
            catch (e) { end = '!' + e.constructor.name; }
            return out.map(show).join(',') + end;
        }
        """;

    private static readonly string[] Walkers = ["next", "forOf", "forOfInGenerator", "spread", "from", "pattern", "patternRest", "suspendedPattern",
        "helper", "toArray", "flatMap", "concat", "zip"];

    /// <summary>
    /// What happens to a collection of 1, 2, 3 at its first value, and what the walk then visits. A Map holds the same
    /// keys with the values 10, 20, 30.
    /// </summary>
    private static readonly (string Name, string Set, string Map, string Visited)[] Changes =
    [
        ("nothing", "", "", "1,2,3"),
        ("add", "c.add(4)", "c.set(4, 40)", "1,2,3,4"),
        ("deleteAhead", "c.delete(2)", "c.delete(2)", "1,3"),
        ("deleteLast", "c.delete(3)", "c.delete(3)", "1,2"),
        ("deleteVisited", "c.delete(1)", "c.delete(1)", "1,2,3"),
        ("deleteThenReAdd", "c.delete(1); c.add(1)", "c.delete(1); c.set(1, 10)", "1,2,3,1"),
        ("deleteAheadThenReAdd", "c.delete(2); c.add(2)", "c.delete(2); c.set(2, 20)", "1,3,2"),
        ("clear", "c.clear()", "c.clear()", "1"),
        ("clearThenAdd", "c.clear(); c.add(4); c.add(1)", "c.clear(); c.set(4, 40); c.set(1, 10)", "1,4,1"),
        // enough dead slots that an append moves the live entries under the walk
        ("compaction", "for (let i = 4; i < 40; i++) { c.add(i); c.delete(i - 2); }", "for (let i = 4; i < 40; i++) { c.set(i, i * 10); c.delete(i - 2); }", "1,38,39"),
    ];

    private static IEnumerable<TestCaseData> ChangeCases()
    {
        foreach (var walker in Walkers)
        {
            foreach (var change in Changes)
            {
                var keys = change.Visited.Split(',');
                var values = string.Join(",", keys.Select(static x => x + "0"));
                var entries = string.Join(",", keys.Select(static x => x + ":" + x + "0"));
                var pairs = string.Join(",", keys.Select(static x => x + ":" + x));

                yield return Case("new Set([1, 2, 3])", "c", change.Set, change.Visited);
                yield return Case("new Set([1, 2, 3])", "c.values()", change.Set, change.Visited);
                yield return Case("new Set([1, 2, 3])", "c.entries()", change.Set, pairs);
                yield return Case("new Map([[1, 10], [2, 20], [3, 30]])", "c", change.Map, entries);
                yield return Case("new Map([[1, 10], [2, 20], [3, 30]])", "c.keys()", change.Map, change.Visited);
                yield return Case("new Map([[1, 10], [2, 20], [3, 30]])", "c.values()", change.Map, values);

                TestCaseData Case(string collection, string source, string script, string expected)
                    => new TestCaseData(walker, collection, source, script, expected)
                        .SetArgDisplayNames(walker, collection.Substring(4, 3), source, change.Name);
            }
        }
    }

    [TestCaseSource(nameof(ChangeCases))]
    public void ACollectionThatChangesUnderTheWalkIsReadLive(string walker, string collection, string source, string change, string expected)
    {
        new Engine().Evaluate($$"""
            {{Harness}}
            const c = {{collection}};
            walk('{{walker}}', {{source}}, function () { {{change}} });
            """).AsString().Should().Be(expected);
    }

    [Test]
    public void AMapValueSetAheadOfTheWalkIsTheOneVisited([ValueSource(nameof(Walkers))] string walker)
    {
        new Engine().Evaluate($$"""
            {{Harness}}
            const c = new Map([[1, 10], [2, 20]]);
            walk('{{walker}}', c.values(), function () { c.set(2, undefined); c.set(3, 30); c.set(2, 'changed'); });
            """).AsString().Should().Be("10,changed,30");
    }

    /// <summary>
    /// What happens to the buffer at the first element. <c>tracking</c> follows the length of its buffer, and
    /// <c>fixed</c> covers bytes 0 to 3 of it, so it is out of bounds once the buffer is shorter.
    /// </summary>
    private static readonly (string View, string Change, string Values, string Keys)[] BufferChanges =
    [
        ("tracking", "", "1,2,3,4", "0,1,2,3"),
        ("tracking", "tracking[2] = 77", "1,2,77,4", "0,1,2,3"),
        ("tracking", "buffer.resize(2)", "1,2", "0,1"),
        ("tracking", "buffer.resize(1)", "1", "0"),
        ("tracking", "buffer.resize(0)", "1", "0"),
        ("tracking", "buffer.resize(6)", "1,2,3,4,0,0", "0,1,2,3,4,5"),
        ("tracking", "buffer.resize(0); buffer.resize(3)", "1,0,0", "0,1,2"),
        ("tracking", "buffer.transfer()", "1!TypeError", "0!TypeError"),
        ("fixed", "buffer.resize(6)", "1,2,3,4", "0,1,2,3"),
        ("fixed", "buffer.resize(3)", "1!TypeError", "0!TypeError"),
        ("fixed", "buffer.resize(3); buffer.resize(4)", "1,2,3,0", "0,1,2,3"),
        ("fixed", "buffer.transfer()", "1!TypeError", "0!TypeError"),
    ];

    private static IEnumerable<TestCaseData> BufferCases()
    {
        foreach (var walker in Walkers)
        {
            foreach (var (view, change, values, keys) in BufferChanges)
            {
                yield return new TestCaseData(walker, view, change, values);
                yield return new TestCaseData(walker, view + ".values()", change, values);
                yield return new TestCaseData(walker, view + ".keys()", change, keys);
            }
        }
    }

    [TestCaseSource(nameof(BufferCases))]
    public void ATypedArrayIsValidatedAndMeasuredAtEveryStep(string walker, string source, string change, string expected)
    {
        new Engine().Evaluate($$"""
            {{Harness}}
            const buffer = new ArrayBuffer(4, { maxByteLength: 8 });
            const tracking = new Uint8Array(buffer);
            const fixed = new Uint8Array(buffer, 0, 4);
            tracking.set([1, 2, 3, 4]);
            walk('{{walker}}', {{source}}, function () { {{change}} });
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The TypeError of a step leaves the iterator done, so nothing calls a <c>return</c> that a script put on its
    /// prototype (https://tc39.es/ecma262/#sec-iteratorstepvalue); leaving the loop early does.
    /// </summary>
    [TestCase("buffer.transfer()", "TypeError 0")]
    [TestCase("throw new RangeError()", "RangeError 1")]
    public void ATypedArrayStepThatThrowsClosesNothing(string change, string expected)
    {
        new Engine().Evaluate($$"""
            (function () {
                const buffer = new ArrayBuffer(4);
                let closed = 0;
                Object.getPrototypeOf([].values()).return = function () { closed++; return {}; };
                try { for (const x of new Uint8Array(buffer)) { {{change}}; } }
                catch (e) { return e.constructor.name + ' ' + closed; }
            })()
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The value of each element type, and nothing in place of an element that is <c>undefined</c> or NaN.
    /// </summary>
    [TestCase("new Float64Array([1.5, NaN, -0])", "1.5,NaN,0")]
    [TestCase("new BigInt64Array([1n, -2n])", "1,-2")]
    [TestCase("new Int32Array([2147483647, -1])", "2147483647,-1")]
    [TestCase("new Uint8Array(0)", "")]
    [TestCase("new Set([undefined, null, NaN])", "undefined,null,NaN")]
    [TestCase("new Map([[undefined, 1], [null, 2]]).keys()", "undefined,null")]
    [TestCase("new Map([[1, undefined], [2, null]]).values()", "undefined,null")]
    [TestCase("'a\\u{1F600}b'", "a,\U0001F600,b")]
    public void EveryConsumerSeesTheSameValues(string source, string expected)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        foreach (var walker in new[] { "next", "forOf", "forOfInGenerator", "from", "helper", "flatMap", "concat", "zip" })
        {
            engine.Evaluate($"walk('{walker}', {source}, function () {{ }})").AsString().Should().Be(expected, walker);
        }

        engine.Evaluate($"[...{source}].map(show).join(',')").AsString().Should().Be(expected);
        engine.Evaluate($"(function () {{ const [...all] = {source}; return all.map(show).join(','); }})()").AsString().Should().Be(expected);
        engine.Evaluate($"(function ([...all]) {{ return all.map(show).join(','); }})({source})").AsString().Should().Be(expected);
        engine.Evaluate($$"""
            (function () {
                const sink = {};
                const run = (function* () { [...(yield, sink).all] = {{source}}; })();
                while (!run.next().done) { }
                return sink.all.map(show).join(',');
            })()
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// A function of the host can answer a C# <c>null</c> where it owes a value. The result object of a step read as
    /// <c>undefined</c> then, and so does the value that is handed over without one. Neither a Set nor the keys of a Map
    /// can hold it, and an element of a typed array and a character of a string are never one.
    /// </summary>
    [TestCase("const c = new Map(); c.set(1, hostNull());", "c.values()")]
    [TestCase("const c = new Map(); setNull(c, 1);", "c.values()")]
    [TestCase("const c = new Set([hostNull()]);", "c.values()")]
    [TestCase("const c = { length: 1, get 0() { return hostNull(); } };", "Array.prototype.values.call(c)")]
    [TestCase("const c = [,]; Object.defineProperty(Array.prototype, 0, { get: hostNull });", "c.values()")]
    public void ANullOfTheHostIsReadAsUndefined(string setup, string source)
    {
        var engine = EngineWithNullsOfTheHost();

        engine.Evaluate($$"""
            (function () {
                {{setup}}
                let seen = '';
                const see = function (name, x) { seen += name + ' ' + typeof x + ', '; };
                see('next', {{source}}.next().value);
                for (const x of {{source}}) { see('forOf', x); }
                see('spread', [...{{source}}][0]);
                see('from', Array.from({{source}})[0]);
                const [a] = {{source}}; see('pattern', a);
                const [...b] = {{source}}; see('patternRest', b[0]);
                (function ([x]) { see('parameter', x); })({{source}});
                const sink = { set first(x) { see('suspendedPattern', x); }, set rest(x) { see('suspendedRest', x[0]); } };
                const run = (function* () {
                    [(yield, sink).first] = {{source}};
                    [...(yield, sink).rest] = {{source}};
                })();
                while (!run.next().done) { }
                return seen;
            })()
            """).AsString().Should().Be(
                "next undefined, forOf undefined, spread undefined, from undefined, pattern undefined, patternRest undefined, "
                + "parameter undefined, suspendedPattern undefined, suspendedRest undefined, ");
    }

    /// <summary>
    /// An entry is CreateArrayFromList(« key, value ») (https://tc39.es/ecma262/#sec-createmapiterator), so it has both of
    /// its elements: a C# <c>null</c> of the host is <c>undefined</c> in it, and not a hole.
    /// </summary>
    [TestCase("const c = new Map(); c.set(0, hostNull());", "c.entries()")]
    [TestCase("const c = new Map(); setNull(c, 0);", "c.entries()")]
    [TestCase("const c = new Set([hostNull()]);", "c.entries()")]
    [TestCase("const c = { length: 1, get 0() { return hostNull(); } };", "Array.prototype.entries.call(c)")]
    [TestCase("const c = [,]; Object.defineProperty(Array.prototype, 0, { get: hostNull });", "c.entries()")]
    public void AnEntryOfANullOfTheHostHasNoHole(string setup, string source)
    {
        var engine = EngineWithNullsOfTheHost();

        engine.Evaluate($$"""
            (function () {
                {{setup}}
                let seen = '';
                const see = function (name, pair) { seen += name + ' ' + Object.keys(pair) + ' ' + typeof pair[1] + ', '; };
                see('next', {{source}}.next().value);
                for (const pair of {{source}}) { see('forOf', pair); }
                see('spread', [...{{source}}][0]);
                see('from', Array.from({{source}})[0]);
                const [a] = {{source}}; see('pattern', a);
                for (const [, value] of {{source}}) { seen += 'destructured ' + typeof value + ', '; }
                for (const [, value = 'default'] of {{source}}) { seen += value; }
                return seen;
            })()
            """).AsString().Should().Be(
                "next 0,1 undefined, forOf 0,1 undefined, spread 0,1 undefined, from 0,1 undefined, pattern 0,1 undefined, "
                + "destructured undefined, default");
    }

    /// <summary>
    /// C# code that enumerates an array skips its holes, so with one the host would get the key alone.
    /// </summary>
    [Test]
    public void TheHostEnumeratesBothElementsOfAnEntryOfItsNull()
    {
        var engine = EngineWithNullsOfTheHost();

        var pair = (JsArray) engine.Evaluate("const c = new Map(); c.set('key', hostNull()); [...c][0]");

        pair.ToList().Should().Equal(JsString.Create("key"), JsValue.Undefined);
    }

    /// <summary>
    /// A C# <c>null</c> marks a deleted entry of a Map and a Set, so it cannot become a key: the lookup refuses it, and
    /// the collection stays as it was.
    /// </summary>
    [TestCase("new Set()", "c.add(hostNull())")]
    [TestCase("new Set()", "addNull(c)")]
    [TestCase("new Map()", "c.set(hostNull(), 1)")]
    public void ANullOfTheHostCannotBecomeAKey(string collection, string store)
    {
        var engine = EngineWithNullsOfTheHost();
        engine.Execute($"const c = {collection};");

        Caught.Exception(() => engine.Execute(store)).Should().BeOfType<ArgumentNullException>();

        engine.Evaluate("c.size + ' ' + [...c].length").AsString().Should().Be("0 0");
    }

    private static Engine EngineWithNullsOfTheHost()
    {
        var engine = new Engine();
        engine.SetValue("hostNull", new ClrFunction(engine, "hostNull", static (_, _) => null!));
        engine.SetValue("setNull", new ClrFunction(engine, "setNull", static (_, arguments) =>
        {
            ((JsMap) arguments[0]).Set(arguments[1], null!);
            return JsValue.Undefined;
        }));
        engine.SetValue("addNull", new ClrFunction(engine, "addNull", static (_, arguments) =>
        {
            ((JsSet) arguments[0]).Add(null!);
            return JsValue.Undefined;
        }));
        return engine;
    }

    private static readonly (string Setup, string Iterator, string Grow)[] Iterators =
    [
        ("const c = new Set([1, 2, 3]);", "c.values()", "c.add(4)"),
        ("const c = new Set([1, 2, 3]);", "c.entries()", "c.add(4)"),
        ("const c = new Map([[1, 1], [2, 2], [3, 3]]);", "c.keys()", "c.set(4, 4)"),
        ("const c = new Map([[1, 1], [2, 2], [3, 3]]);", "c.values()", "c.set(4, 4)"),
        ("const c = new Map([[1, 1], [2, 2], [3, 3]]);", "c.entries()", "c.set(4, 4)"),
        ("const c = '123';", "c[Symbol.iterator]()", ""),
        ("const b = new ArrayBuffer(3, { maxByteLength: 4 }), c = new Uint8Array(b); c.set([1, 2, 3]);", "c.values()", "b.resize(4)"),
        ("const b = new ArrayBuffer(3, { maxByteLength: 4 }), c = new Uint8Array(b); c.set([1, 2, 3]);", "c.keys()", "b.resize(4)"),
        ("const b = new ArrayBuffer(3, { maxByteLength: 4 }), c = new Uint8Array(b); c.set([1, 2, 3]);", "c.entries()", "b.resize(4)"),
    ];

    private static IEnumerable<TestCaseData> IteratorCases() => Iterators.Select(static x => new TestCaseData(x.Setup, x.Iterator, x.Grow));

    /// <summary>
    /// Once the closure of the iterator has returned it runs no step again, whatever the collection holds by then.
    /// </summary>
    [TestCaseSource(nameof(IteratorCases))]
    public void AnExhaustedIteratorStaysExhausted(string setup, string iterator, string grow)
    {
        new Engine().Evaluate($$"""
            (function () {
                {{setup}}
                const it = {{iterator}};
                let n = 0;
                for (const x of it) { n++; }
                {{grow}};
                for (const x of it) { n += 100; }
                const [a, , ...rest] = it;
                return [n, a, rest.length, [...it].length, Array.from(it).length, it.next().done].join();
            })()
            """).AsString().Should().Be("3,,0,0,0,true");
    }

    /// <summary>
    /// The same after a detach: a finished iterator no longer validates its array.
    /// </summary>
    [TestCase("values")]
    [TestCase("keys")]
    [TestCase("entries")]
    public void AnExhaustedTypedArrayIteratorIgnoresADetach(string kind)
    {
        new Engine().Evaluate($$"""
            (function () {
                const buffer = new ArrayBuffer(2);
                const it = new Uint8Array(buffer).{{kind}}();
                let n = 0;
                for (const x of it) { n++; }
                buffer.transfer();
                for (const x of it) { n += 100; }
                return n + ' ' + [...it].length;
            })()
            """).AsString().Should().Be("2 0");
    }

    /// <summary>
    /// A native step and a call to <c>next</c> move the same iterator: a loop that is left early leaves the rest to the
    /// next consumer, an elision takes one value, and a <c>next</c> inside a loop takes the loop's following one.
    /// </summary>
    [TestCaseSource(nameof(IteratorCases))]
    public void NativeStepsAndCallsToNextShareOnePosition(string setup, string iterator, string grow)
    {
        _ = grow;
        new Engine().Evaluate($$"""
            (function () {
                {{setup}}
                const id = function (x) { return Array.isArray(x) ? x.join(':') : String(x); };
                const all = [];
                for (let it = {{iterator}}, r; !(r = it.next()).done;) { all.push(id(r.value)); }
                const [one, two, three] = all;

                const left = {{iterator}};
                for (const x of left) { if (id(x) !== one) { return 'first'; } break; }
                if (id(left.next().value) !== two) { return 'second'; }
                if ([...left].map(id).join() !== three) { return 'third'; }

                const [, afterElision] = {{iterator}};
                if (id(afterElision) !== two) { return 'elision'; }
                if ((function ([, x]) { return id(x); })({{iterator}}) !== two) { return 'parameter elision'; }

                const interleaved = {{iterator}};
                const seen = [];
                for (const x of interleaved) { seen.push(id(x)); seen.push(id(interleaved.next().value)); }
                return seen.join() === [one, two, three, 'undefined'].join() ? 'ok' : seen.join();
            })()
            """).AsString().Should().Be("ok");
    }

    /// <summary>
    /// An elision steps a string by code point, a lone surrogate included
    /// (https://tc39.es/ecma262/#sec-%stringiteratorprototype%.next).
    /// </summary>
    [TestCase(@"'\u{1F600}x'", "78")]
    [TestCase(@"'\uD800x'", "78")]
    [TestCase(@"'\uDC00\u{1F600}'", "1f600")]
    [TestCase(@"'\uD800\uD800\uDC00'", "10000")]
    public void AnElisionTakesOneCodePointOfAString(string source, string expected)
    {
        new Engine().Evaluate($"(function () {{ const [, x] = {source}; return x.codePointAt(0).toString(16); }})()")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// The iterator record holds the <c>next</c> it read when the loop began
    /// (https://tc39.es/ecma262/#sec-getiteratorfrommethod), so one that is replaced under the loop drives the next loop
    /// and not this one, and an own one drives its own iterator only.
    /// </summary>
    [TestCase("new Set([1, 2, 3])")]
    [TestCase("new Map([[1, 1], [2, 2], [3, 3]]).keys()")]
    [TestCase("'123'")]
    [TestCase("new Uint8Array([1, 2, 3])")]
    public void ANextReplacedUnderTheLoopDrivesTheNextLoop(string source)
    {
        new Engine().Evaluate($$"""
            (function () {
                const make = function () { return ({{source}})[Symbol.iterator](); };
                const proto = Object.getPrototypeOf(make());
                const replacement = function () { return { value: 'R', done: this.over || !(this.over = true) }; };
                const seen = [];

                const own = make();
                own.next = replacement;
                for (const x of own) { seen.push(x); }
                for (const x of make()) { seen.push(x); proto.next = replacement; }
                for (const x of make()) { seen.push(x); }
                seen.push(...make());
                return seen.join();
            })()
            """).AsString().Should().Be("R,1,2,3,R,R");
    }

    [TestCase("Map", "new Map([[1, 2]])")]
    [TestCase("Set", "new Set([1])")]
    [TestCase("String", "'a'")]
    [TestCase("Uint8Array", "new Uint8Array([1])")]
    public void AnIteratorMethodReplacedOnThePrototypeIsCalled(string constructor, string source)
    {
        new Engine().Evaluate($$"""
            (function () {
                const source = {{source}};
                for (const x of source) { }
                {{constructor}}.prototype[Symbol.iterator] = function () { return ['R', 'S'].values(); };
                const seen = [];
                for (const x of source) { seen.push(x); }
                const [a, b] = source;
                return seen.concat(...source, a, b, Array.from(source)).join();
            })()
            """).AsString().Should().Be("R,S,R,S,R,S,R,S");
    }

    /// <summary>
    /// A collection that grows as fast as it is walked never ends, and the limits of the engine still stop it.
    /// </summary>
    [TestCase("for (const x of c) { c.add(x + 1); }")]
    [TestCase("Array.from(c, function (x) { c.add(x + 1); })")]
    [TestCase("c.values().forEach(function (x) { c.add(x + 1); })")]
    [TestCase("c.values().map(function (x) { c.add(x + 1); return x; }).toArray()")]
    public void AWalkThatNeverEndsMeetsTheStatementLimit(string script)
    {
        var engine = new Engine(static options => options.LimitStatements(5_000));
        Caught.Exception(() => engine.Execute("const c = new Set([1]); " + script))
            .Should().BeOfType<StatementsCountOverflowException>();
    }

    /// <summary>
    /// A step that yields one value hands it over as it is: the iterator allocates nothing, where the result object took
    /// close to 100 bytes. The values here are numbers and strings the engine holds ready.
    /// </summary>
    [TestCase("new Set(numbers).values()")]
    [TestCase("new Map(numbers.map(x => [x, x])).keys()")]
    [TestCase("new Map(numbers.map(x => [x, x])).values()")]
    [TestCase("'abcde'.repeat(200)[Symbol.iterator]()")]
    [TestCase("new Uint16Array(numbers).values()")]
    [TestCase("new Uint16Array(numbers).keys()")]
    public void AStepOfOneValueAllocatesNothing(string source)
    {
        AllocatedPerStep(source, static iterator => iterator.TryStepValue(out _)).Should().Be(0);
    }

    /// <summary>
    /// A step that yields an entry allocates the pair the script asked for, and nothing around it.
    /// </summary>
    [TestCase("new Set(numbers).entries()")]
    [TestCase("new Map(numbers.map(x => [x, x])).entries()")]
    [TestCase("new Uint16Array(numbers).entries()")]
    [TestCase("Array.prototype.entries.call({ length: numbers.length })")]
    public void AStepOfAnEntryAllocatesOnlyThePair(string source)
    {
        AllocatedPerStep(source, static iterator => iterator.TryStepValue(out _)).Should().Be(PairSize());

        static double PairSize()
        {
            const int Pairs = 1000;
            var engine = new Engine();
            Build(engine);

            var before = GC.GetAllocatedBytesForCurrentThread();
            Build(engine);
            return (double) (GC.GetAllocatedBytesForCurrentThread() - before) / Pairs;

            static void Build(Engine engine)
            {
                for (var i = 0; i < Pairs; i++)
                {
                    _ = new JsArray(engine, [JsNumber.Create(i), JsNumber.Create(i)]);
                }
            }
        }
    }

    /// <summary>
    /// An elision wants no value, so an entry step builds no pair for it.
    /// </summary>
    [TestCase("new Set(numbers).entries()")]
    [TestCase("new Map(numbers.map(x => [x, x])).entries()")]
    public void AnEntryNobodyWantsIsNotBuilt(string source)
    {
        AllocatedPerStep(source, static iterator => iterator.TryStepWithoutValue()).Should().Be(0);
    }

    /// <summary>
    /// The record a built-in makes of an iterator it steps itself is the iterator, as in a <c>for</c>-<c>of</c>, as long as
    /// its <c>next</c> is the built-in one.
    /// </summary>
    [TestCase("[1, 2].values()")]
    [TestCase("[1, 2].entries()")]
    [TestCase("new Set([1, 2]).values()")]
    [TestCase("new Map([[1, 2]]).entries()")]
    [TestCase("new Uint8Array([1, 2]).values()")]
    [TestCase("'ab'[Symbol.iterator]()")]
    [TestCase("'ab'.matchAll(/./g)")]
    public void ABuiltInIteratorIsItsOwnRecordWhileItsNextIsInPlace(string source)
    {
        var engine = new Engine();
        var untouched = (IteratorInstance) engine.Evaluate(source);
        IteratorInstance.GetIteratorDirect(untouched).Should().BeSameAs(untouched);

        var ownNext = (IteratorInstance) engine.Evaluate($"Object.assign({source}, {{ next() {{ return {{ done: true }}; }} }})");
        IteratorInstance.GetIteratorDirect(ownNext).Should().BeOfType<IteratorInstance.ObjectIterator>();

        engine.Execute($"Object.getPrototypeOf({source}).next = function () {{ return {{ done: true }}; }};");
        IteratorInstance.GetIteratorDirect(untouched).Should().BeOfType<IteratorInstance.ObjectIterator>();
        IteratorInstance.GetIteratorDirect((IteratorInstance) engine.Evaluate(source)).Should().BeOfType<IteratorInstance.ObjectIterator>();
    }

    /// <summary>
    /// A <c>next</c> that a script puts in the place of the built-in one drives every built-in that steps the iterator.
    /// </summary>
    [TestCase("new Set([1, 2]).values().toArray()", "r,r")]
    [TestCase("new Set([1, 2]).values().map(x => x + x).toArray()", "rr,rr")]
    [TestCase("[...[0].values().flatMap(() => new Set([1, 2]))]", "r,r")]
    [TestCase("[...Iterator.concat(new Set([1, 2]))]", "r,r")]
    [TestCase("[...Iterator.zip([new Set([1, 2])])]", "r,r")]
    [TestCase("[...new Set([0]).union(new Set([1, 2]))]", "0,r")]
    public void AReplacedNextDrivesEveryBuiltInThatSteps(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            const proto = Object.getPrototypeOf(new Set().values());
            const next = proto.next;
            proto.next = function () { const r = next.call(this); return r.done || r.value === 0 ? r : { done: false, value: 'r' }; };
            """);
        engine.Evaluate($"({script}).join()").AsString().Should().Be(expected);
    }

    private static double AllocatedPerStep(string source, Func<IteratorInstance, bool> step)
    {
        const int Steps = 1000;
        var engine = new Engine();
        engine.Execute($"const numbers = Array.from({{ length: {Steps} }}, (_, i) => i);");

        // The first pass is the warm-up: whatever the step sets up once is not counted.
        Walk();
        return Walk();

        double Walk()
        {
            var iterator = (IteratorInstance) engine.Evaluate(source);
            iterator.ToIteratorRecord().Should().BeSameAs(iterator);

            var taken = 0;
            var before = GC.GetAllocatedBytesForCurrentThread();
            while (step(iterator))
            {
                taken++;
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            taken.Should().Be(Steps);
            return (double) allocated / Steps;
        }
    }
}
