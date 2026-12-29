#nullable enable

using System.Reflection;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A built-in function runs in its own realm
/// (<a href="https://tc39.es/ecma262/#sec-built-in-function-objects">Built-in Function Objects</a>), so the objects it
/// creates and the errors it raises belong to that realm, whichever realm calls it and whichever made the receiver. A
/// prototype used to take the realm that ran when something first touched it. The second realm comes from
/// <c>$262.createRealm()</c>, whose identities a ShadowRealm would hide.
/// </summary>
public class BuiltInRealmTests
{
    private const string Prelude = """
        const other = $262.createRealm().global;
        const helpers = `
            const proto = Object.getPrototypeOf;
            const collect = f => { let r; f((...args) => { r = args; }); return r; };
            const thrownBy = f => { try { f(); } catch (e) { return e.constructor; } return 'nothing thrown'; };`;
        // The text is compiled in the realm that calls, and g is the global object of the realm whose built-ins it calls.
        const inCaller = (caller, text, g) => caller.eval('(g => { ' + helpers + ' return ' + text + '; })')(g);
        const check = (actual, expected) => [[globalThis, other], [other, globalThis], [other, other], [globalThis, globalThis]]
            .map(([caller, g]) => inCaller(caller, actual, g) === inCaller(caller, expected, g)).join();
        """;

    private static Engine CreateEngine()
    {
        var engine = new Engine();
        Test262Object.Install(engine);
        engine.Execute(Prelude);
        return engine;
    }

    [Test]
    public void WhatTheBuiltInsOfARealmReachBelongsToThatRealm()
    {
        var engine = new Engine();
        var realm = engine._host.CreateRealm();
        var queue = new Queue<(ObjectInstance Object, string Path)>();
        var seen = new HashSet<ObjectInstance>();
        var wrong = new List<string>();
        var checkedObjects = 0;

        void Add(JsValue? value, string path)
        {
            if (value is ObjectInstance o && seen.Add(o))
            {
                queue.Enqueue((o, path));
            }
        }

        Add(realm.GlobalObject, "globalThis");

        // what no property leads to, such as %IteratorHelperPrototype%
        foreach (var property in typeof(Intrinsics).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            try
            {
                Add(property.GetValue(realm.Intrinsics) as ObjectInstance, $"%{property.Name}%");
            }
            catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException)
            {
                // an interface of the web APIs, which this engine did not ask for
            }
        }

        while (queue.Count > 0)
        {
            var (o, path) = queue.Dequeue();
            var owner = o switch
            {
                Function function => function._realm,
                Prototype prototype => prototype._realm,
                _ => null,
            };

            if (owner is not null)
            {
                checkedObjects++;
                if (!ReferenceEquals(owner, realm))
                {
                    wrong.Add(path);
                    continue;
                }
            }

            Add(o.Prototype, path + ".[[Prototype]]");
            foreach (var key in o.GetOwnPropertyKeys(Types.String | Types.Symbol))
            {
                var descriptor = o.GetOwnProperty(key);
                Add(descriptor.Get, $"get {path}.{key}");
                Add(descriptor.Set, $"set {path}.{key}");
                Add(descriptor.IsAccessorDescriptor() ? null : descriptor.Value, $"{path}.{key}");
            }
        }

        string.Join(", ", wrong).Should().BeEmpty();
        // The walk got to the built-ins. .NET Framework has fewer of them.
        checkedObjects.Should().BeGreaterThan(900);
    }

    [TestCase("Date.prototype.getTime")]
    [TestCase("Date.prototype.toISOString")]
    [TestCase("Date.prototype.toTemporalInstant")]
    [TestCase("BigInt.prototype.toString")]
    [TestCase("BigInt.prototype.valueOf")]
    [TestCase("DataView.prototype.getInt8")]
    [TestCase("DataView.prototype.setInt8")]
    [TestCase("ArrayBuffer.prototype.slice")]
    [TestCase("ArrayBuffer.prototype.resize")]
    [TestCase("ArrayBuffer.prototype.transfer")]
    [TestCase("SharedArrayBuffer.prototype.slice")]
    [TestCase("SharedArrayBuffer.prototype.grow")]
    [TestCase("Uint8Array.prototype.toHex")]
    [TestCase("Uint8Array.prototype.setFromHex")]
    [TestCase("RegExp.prototype.test")]
    [TestCase("RegExp.prototype.exec", "{}")]
    [TestCase("RegExp.prototype[Symbol.replace]")]
    [TestCase("Iterator.prototype[Symbol.dispose]")]
    [TestCase("Iterator.prototype[Symbol.dispose]", "{ return: 1 }")]
    [TestCase("eval('Object.getPrototypeOf(function* () { })').prototype.next", "1")]
    public void AMethodThrowsTheTypeErrorOfItsRealm(string method, string receiver = "undefined")
    {
        CreateEngine().Evaluate($"check({Quote($"thrownBy(() => g.{method}.call({receiver}))")}, 'g.TypeError')")
            .AsString().Should().Be("true,true,true,true");
    }

    // the constructor of Set, called without new, and with an add that is no function
    [TestCase("thrownBy(() => g.Set())", "g.TypeError")]
    [TestCase("thrownBy(() => Reflect.construct(g.Set, [[1]], Object.assign(function () { }, { prototype: {} })))", "g.TypeError")]

    // a new WeakSet with an add that is no function, when a script has read the original one and when none has
    [TestCase("thrownBy(() => { g.WeakSet.prototype.add = 5; new g.WeakSet([{}]); })", "g.TypeError")]
    [TestCase("thrownBy(() => Reflect.construct(g.WeakSet, [[{}]], Object.assign(function () { }, { prototype: {} })))", "g.TypeError")]
    [TestCase("proto(new g.WeakSet([{}]))", "g.WeakSet.prototype")]

    // an exec that answers neither null nor an object, and one that is missing
    [TestCase("thrownBy(() => g.RegExp.prototype.test.call({ exec() { return 1; } }, ''))", "g.TypeError")]
    [TestCase("thrownBy(() => g.RegExp.prototype.test.call({}, ''))", "g.TypeError")]
    [TestCase("thrownBy(() => g.RegExp.prototype[Symbol.search].call({ exec() { return 1; } }, ''))", "g.TypeError")]

    // the options of base64
    [TestCase("thrownBy(() => g.Uint8Array.fromBase64('', 1))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Uint8Array.fromBase64('', { alphabet: 'x' }))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Uint8Array.fromBase64('', { lastChunkHandling: 'x' }))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Uint8Array.prototype.setFromBase64.call(new Uint8Array(1), '', { lastChunkHandling: 'x' }))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Uint8Array.prototype.toBase64.call(new Uint8Array(1), 1))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Uint8Array.prototype.toBase64.call(new Uint8Array(1), { alphabet: 'x' }))", "g.TypeError")]

    // the entries of a Map, a WeakMap and Object.fromEntries: one that is no object, and a set that is no function
    [TestCase("thrownBy(() => new g.Map([1]))", "g.TypeError")]
    [TestCase("thrownBy(() => new g.WeakMap([1]))", "g.TypeError")]
    [TestCase("thrownBy(() => g.Object.fromEntries([1]))", "g.TypeError")]
    [TestCase("thrownBy(() => Reflect.construct(g.Map, [[[1, 2]]], Object.assign(function () { }, { prototype: {} })))", "g.TypeError")]
    [TestCase("thrownBy(() => Reflect.construct(g.WeakMap, [[[{}, 2]]], Object.assign(function () { }, { prototype: {} })))", "g.TypeError")]

    // a new Set, for an argument that is a Set and for one that only looks like one
    [TestCase("proto(g.Set.prototype.union.call(new Set([1]), new Set([2])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.intersection.call(new Set([1]), new Set([1])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.intersection.call(new Set([1, 2]), new Map([[1, 1]])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.difference.call(new Set([1]), new Set([1])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.difference.call(new Set([1, 2]), new Map([[1, 1]])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.symmetricDifference.call(new Set([1]), new Set([1])))", "g.Set.prototype")]
    [TestCase("proto(g.Set.prototype.symmetricDifference.call(new Set([1]), new Map([[1, 1]])))", "g.Set.prototype")]

    // a new buffer
    [TestCase("proto(g.ArrayBuffer.prototype.transfer.call(new ArrayBuffer(8)))", "g.ArrayBuffer.prototype")]
    [TestCase("proto(g.ArrayBuffer.prototype.transferToFixedLength.call(new ArrayBuffer(8)))", "g.ArrayBuffer.prototype")]
    [TestCase("thrownBy(() => g.ArrayBuffer.prototype.transfer.call(new ArrayBuffer(8), 2 ** 40))", "g.RangeError")]

    // new Date with each kind of argument, and what its methods return
    [TestCase("proto(new g.Date())", "g.Date.prototype")]
    [TestCase("proto(new g.Date(0))", "g.Date.prototype")]
    [TestCase("proto(new g.Date('2020-01-02'))", "g.Date.prototype")]
    [TestCase("proto(new g.Date(new Date(0)))", "g.Date.prototype")]
    [TestCase("proto(new g.Date(2020, 1))", "g.Date.prototype")]

    // arrays
    [TestCase("proto(g.Object.keys({ a: 1 }))", "g.Array.prototype")]
    [TestCase("proto(g.Object.values({ a: 1 }))", "g.Array.prototype")]
    [TestCase("proto(g.Object.entries({ a: 1 }))", "g.Array.prototype")]
    [TestCase("proto(g.Object.entries({ a: 1 })[0])", "g.Array.prototype")]
    [TestCase("proto(g.Object.groupBy([1], () => 'a').a)", "g.Array.prototype")]
    [TestCase("proto(g.Map.groupBy([1], () => 'a').get('a'))", "g.Array.prototype")]
    [TestCase("proto(g.Array.prototype.slice.call([1, 2]))", "g.Array.prototype")]
    [TestCase("proto(g.Array.prototype.map.call([1, 2], x => x))", "g.Array.prototype")]
    [TestCase("proto(g.Array.prototype.splice.call([1, 2], 0, 1))", "g.Array.prototype")]
    [TestCase("proto(g.RegExp.prototype.exec.call(/a/, 'a'))", "g.Array.prototype")]
    [TestCase("proto(g.RegExp.prototype.exec.call(new RegExp(''), 'a'))", "g.Array.prototype")]
    [TestCase("proto(g.RegExp.prototype.exec.call(/(?<x>a)/d, 'a').indices)", "g.Array.prototype")]
    [TestCase("proto(g.RegExp.prototype.exec.call(/(?<x>a)/d, 'a').indices[0])", "g.Array.prototype")]
    [TestCase("proto(g.RegExp.prototype[Symbol.match].call(/a/g, 'a'))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.getCanonicalLocales('en'))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.supportedValuesOf('unit'))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.Collator.supportedLocalesOf('en'))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.NumberFormat.supportedLocalesOf('en'))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.NumberFormat.prototype.formatToParts.call(new Intl.NumberFormat('en'), 1))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.NumberFormat.prototype.formatToParts.call(new Intl.NumberFormat('en'), 1)[0])", "g.Object.prototype")]
    [TestCase("proto(g.Intl.DateTimeFormat.prototype.formatToParts.call(new Intl.DateTimeFormat('en'), 0)[0])", "g.Object.prototype")]
    [TestCase("proto(g.Intl.ListFormat.prototype.formatToParts.call(new Intl.ListFormat('en'), ['a', 'b']))", "g.Array.prototype")]
    [TestCase("proto(g.Intl.ListFormat.prototype.formatToParts.call(new Intl.ListFormat('en'), ['a', 'b'])[0])", "g.Object.prototype")]
    [TestCase("proto(g.Intl.RelativeTimeFormat.prototype.formatToParts.call(new Intl.RelativeTimeFormat('en'), 2, 'day')[0])", "g.Object.prototype")]
    [TestCase("proto(g.Intl.DurationFormat.prototype.formatToParts.call(new Intl.DurationFormat('en'), { hours: 1 })[0])", "g.Object.prototype")]
    [TestCase("proto(g.Intl.Locale.prototype.getCalendars.call(new Intl.Locale('en')))", "g.Array.prototype")]

    // plain objects
    [TestCase("proto(g.Object.fromEntries([['a', 1]]))", "g.Object.prototype")]
    [TestCase("proto(g.Object.getOwnPropertyDescriptors({ a: 1 }))", "g.Object.prototype")]
    [TestCase("proto(g.Intl.Collator.prototype.resolvedOptions.call(new Intl.Collator('en')))", "g.Object.prototype")]
    [TestCase("proto(g.Intl.DateTimeFormat.prototype.resolvedOptions.call(new Intl.DateTimeFormat('en')))", "g.Object.prototype")]
    [TestCase("proto(g.Intl.PluralRules.prototype.resolvedOptions.call(new Intl.PluralRules('en')).pluralCategories)", "g.Array.prototype")]
    [TestCase("proto(g.JSON.parse('{}'))", "g.Object.prototype")]
    [TestCase("proto(g.JSON.parse('{ \"a\": [{ \"b\": 1 }] }').a)", "g.Array.prototype")]
    [TestCase("proto(g.JSON.parse('{ \"a\": [{ \"b\": 1 }] }').a[0])", "g.Object.prototype")]
    [TestCase("proto(g.JSON.parse('[{}]', (key, value) => value)[0])", "g.Object.prototype")]
    [TestCase("thrownBy(() => g.JSON.parse('{'))", "g.SyntaxError")]
    [TestCase("proto(collect(f => g.JSON.stringify(1, function () { f(this); }))[0])", "g.Object.prototype")]
    [TestCase("thrownBy(() => g.JSON.stringify(1n))", "g.TypeError")]
    [TestCase("thrownBy(() => { const o = {}; o.self = o; g.JSON.stringify(o); })", "g.TypeError")]
    [TestCase("thrownBy(() => { const a = []; a[0] = a; g.JSON.stringify(a); })", "g.TypeError")]
    [TestCase("proto(g.Object.getOwnPropertyDescriptor({ a: 1 }, 'a'))", "g.Object.prototype")]
    [TestCase("proto(g.Object.getOwnPropertyDescriptor({ get a() { return 1; } }, 'a'))", "g.Object.prototype")]
    [TestCase("proto(g.Object.getOwnPropertyDescriptors({ a: 1 }).a)", "g.Object.prototype")]
    [TestCase("proto(g.Reflect.getOwnPropertyDescriptor({ a: 1 }, 'a'))", "g.Object.prototype")]

    // promises and functions
    [TestCase("proto(g.Promise.withResolvers())", "g.Object.prototype")]
    [TestCase("proto(g.Promise.withResolvers().resolve)", "g.Function.prototype")]
    [TestCase("proto(collect(f => new g.Promise(f))[0])", "g.Function.prototype")]
    [TestCase("proto(g.Proxy.revocable({}, {}).revoke)", "g.Function.prototype")]
    [TestCase("proto(Object.getOwnPropertyDescriptor(g.RegExp, 'input').get)", "g.Function.prototype")]
    [TestCase("proto(g.RegExp.prototype.exec)", "g.Function.prototype")]

    // iterators, whose own prototypes no property leads to
    [TestCase("proto(proto(g.Iterator.prototype.map.call([1].values(), x => x)))", "g.Iterator.prototype")]
    [TestCase("proto(proto(g.Iterator.prototype.take.call([1].values(), 1)))", "g.Iterator.prototype")]
    [TestCase("g.Iterator.prototype.constructor", "g.Iterator")]
    [TestCase("thrownBy(() => { g.Iterator.prototype.constructor = 1; })", "g.TypeError")]
    [TestCase("proto(g.DisposableStack.prototype)", "g.Object.prototype")]
    [TestCase("proto(g.AsyncDisposableStack.prototype)", "g.Object.prototype")]

    // Temporal
    [TestCase("proto(g.Date.prototype.toTemporalInstant.call(new Date(0)))", "g.Temporal.Instant.prototype")]
    [TestCase("proto(g.Temporal.PlainYearMonth.prototype.until.call(Temporal.PlainYearMonth.from('2020-01'), '2020-01'))", "g.Temporal.Duration.prototype")]
    [TestCase("proto(g.Temporal.PlainYearMonth.prototype.since.call(Temporal.PlainYearMonth.from('2020-01'), '2020-02'))", "g.Temporal.Duration.prototype")]
    [TestCase("proto(g.Temporal.PlainTime.prototype.until.call(Temporal.PlainTime.from('10:00'), '11:00'))", "g.Temporal.Duration.prototype")]
    public void WhatABuiltInCreatesBelongsToItsRealm(string actual, string expected)
    {
        CreateEngine().Evaluate($"check({Quote(actual)}, {Quote(expected)})").AsString().Should().Be("true,true,true,true");
    }

    // proposals that Node does not have
    [TestCase("proto(g.ArrayBuffer.prototype.transferToImmutable.call(new ArrayBuffer(8)))", "g.ArrayBuffer.prototype")]
    [TestCase("proto(g.ArrayBuffer.prototype.sliceToImmutable.call(new ArrayBuffer(8)))", "g.ArrayBuffer.prototype")]
    [TestCase("proto(g.Iterator.prototype.chunks.call([1].values(), 1).next().value)", "g.Array.prototype")]
    [TestCase("proto(g.Iterator.prototype.chunks.call([1].values(), 2).next().value)", "g.Array.prototype")]
    [TestCase("proto(g.Iterator.prototype.windows.call([1].values(), 1).next().value)", "g.Array.prototype")]
    [TestCase("proto(g.Iterator.prototype.windows.call([1].values(), 2, 'allow-partial').next().value)", "g.Array.prototype")]
    [TestCase("proto(g.Iterator.zip([[1], [2]]).next().value)", "g.Array.prototype")]
    [TestCase("proto(proto(g.Iterator.concat([1])))", "g.Iterator.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.toArray.call((async function* () { })()))", "g.Promise.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.forEach.call((async function* () { })(), () => { }))", "g.Promise.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.reduce.call((async function* () { })(), () => { }, 1))", "g.Promise.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.some.call((async function* () { })(), () => { }))", "g.Promise.prototype")]
    [TestCase("proto(proto(g.AsyncIterator.prototype.map.call((async function* () { })(), x => x)))", "g.AsyncIterator.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.map.call((async function* () { })(), x => x).next())", "g.Promise.prototype")]
    [TestCase("proto(g.AsyncIterator.prototype.map.call((async function* () { })(), x => x).return())", "g.Promise.prototype")]
    [TestCase("proto(proto(g.AsyncIterator.from({ next() { } })))", "g.AsyncIterator.prototype")]
    [TestCase("proto(proto(g.AsyncIterator.from([1])))", "g.AsyncIterator.prototype")]
    [TestCase("g.AsyncIterator.prototype.constructor", "g.AsyncIterator")]
    public void WhatABuiltInOfAProposalCreatesBelongsToItsRealm(string actual, string expected)
        => WhatABuiltInCreatesBelongsToItsRealm(actual, expected);

    // the checks of the arguments
    [TestCase("g.Iterator.prototype.map.call([1].values(), 1)")]
    [TestCase("g.Iterator.prototype.take.call([1].values(), NaN)", "RangeError")]
    [TestCase("g.Iterator.prototype.drop.call([1].values(), -1)", "RangeError")]
    [TestCase("g.AsyncIterator.prototype.map.call({ next() { } }, 1)")]
    [TestCase("g.AsyncIterator.prototype.take.call({ next() { } }, NaN)", "RangeError")]

    // the step of a helper
    [TestCase("g.Iterator.prototype.flatMap.call([1].values(), x => x).next()")]
    [TestCase("g.Iterator.prototype.flatMap.call([1].values(), x => ({ [Symbol.iterator]() { return 1; } })).next()")]
    [TestCase("g.Iterator.concat({ [Symbol.iterator]() { return 1; } }).next()")]
    [TestCase("g.Iterator.zip([[], [1]], { mode: 'strict' }).next()")]
    [TestCase("g.Iterator.zip([[1], []], { mode: 'strict' }).next()")]

    // a call of a helper that is running
    [TestCase("const h = g.Iterator.prototype.map.call([1].values(), () => h.next()); h.next()")]
    [TestCase("const h = g.Iterator.prototype.map.call([1].values(), () => h.return()); h.next()")]
    [TestCase("const h = g.Iterator.concat({ [Symbol.iterator]() { return { next() { h.next(); } }; } }); h.next()")]
    [TestCase("const h = g.Iterator.concat({ [Symbol.iterator]() { return { next() { h.return(); } }; } }); h.next()")]
    [TestCase("const h = g.Iterator.zip([{ next() { h.next(); } }]); h.next()")]
    [TestCase("const h = g.Iterator.zip([{ next() { h.return(); } }]); h.next()")]
    public void AnIteratorHelperThrowsTheErrorOfItsRealm(string script, string error = "TypeError")
    {
        CreateEngine().Evaluate($"check({Quote($"thrownBy(() => {{ {script}; }})")}, 'g.{error}')")
            .AsString().Should().Be("true,true,true,true");
    }

    /// <summary>
    /// An asynchronous helper rejects in a job, long after the method was called.
    /// </summary>
    // a return() that answers no object, or is no function
    [TestCase("other.AsyncIterator.prototype.some.call(source, () => true)")]
    [TestCase("other.AsyncIterator.prototype.every.call(source, () => false)")]
    [TestCase("other.AsyncIterator.prototype.find.call(source, () => true)")]
    [TestCase("other.AsyncIterator.prototype.take.call(source, 0).next()")]
    [TestCase("other.AsyncIterator.prototype.map.call(source, x => x).return()")]
    [TestCase("other.AsyncIterator.prototype[Symbol.asyncDispose].call({ return: 1 })")]
    [TestCase("(async () => { const h = other.AsyncIterator.prototype.flatMap.call(source, () => source); await h.next(); await h.return(); })()")]

    // an error that is raised where no realm is known, and that the helper makes
    [TestCase("other.AsyncIterator.prototype.map.call({ next: noRealm }, x => x).next()")]
    [TestCase("other.AsyncIterator.prototype.map.call(source, noRealm).next()")]
    [TestCase("other.AsyncIterator.prototype.filter.call(source, noRealm).next()")]
    [TestCase("other.AsyncIterator.prototype.flatMap.call(source, noRealm).next()")]
    [TestCase("other.AsyncIterator.prototype.flatMap.call(source, () => ({ next: noRealm })).next()")]
    [TestCase("other.AsyncIterator.prototype.map.call({ next: () => Object.defineProperty({}, 'done', { get: noRealm }) }, x => x).next()")]
    [TestCase("other.AsyncIterator.prototype.map.call({ next: () => Object.defineProperty({}, 'value', { get: noRealm }) }, x => x).next()")]
    public void AnAsyncIteratorHelperRejectsWithTheErrorOfItsRealm(string promise)
    {
        var engine = CreateEngine();
        engine.Execute($$"""
            let outcome = 'pending';
            const source = { next() { return { done: false, value: 1 }; }, return() { return 1; } };
            const noRealm = other.Math.abs.bind(null, Symbol());
            {{promise}}.then(
                () => { outcome = 'fulfilled'; },
                e => { outcome = e.constructor.name + (e.constructor === other.TypeError ? ' of the other realm' : ' of this realm'); });
            """);
        engine.Evaluate("outcome").AsString().Should().Be("TypeError of the other realm");
    }

    /// <summary>
    /// When a host function that throws ends the steps, their promise is rejected with an error of the realm that a
    /// <c>throw</c> of theirs has.
    /// </summary>
    [TestCase("other.Array.fromAsync([1], stop)")]
    [TestCase("other.AsyncIterator.prototype.forEach.call(source, stop)")]
    [TestCase("other.AsyncIterator.prototype.map.call(source, stop).next()")]
    // the next() of this realm, for a helper that the other one made
    [TestCase("AsyncIterator.prototype.map.call(source, stop).next.call(other.AsyncIterator.prototype.map.call(source, stop))")]
    public void AnInterruptedBuiltInRejectsWithTheErrorOfItsRealm(string promise)
    {
        var engine = CreateEngine();
        engine.SetValue("stop", new Action(() => throw new InvalidOperationException()));

        var act = () => engine.Execute($$"""
            const source = { next() { return { done: false, value: 1 }; }, return() { return {}; } };
            const interrupted = {{promise}};
            """);
        act.Should().Throw<InvalidOperationException>();

        engine.Execute("""
            let outcome = 'pending';
            interrupted.then(
                () => { outcome = 'fulfilled'; },
                e => { outcome = e.constructor.name + (e.constructor === other.Error ? ' of the other realm' : ' of this realm'); });
            """);
        engine.Evaluate("outcome").AsString().Should().Be("Error of the other realm");
    }

    /// <summary>
    /// The promise of <c>importValue</c>
    /// (<a href="https://tc39.es/proposal-shadowrealm/#sec-shadowrealm.prototype.importvalue">ShadowRealm.prototype.importValue</a>).
    /// </summary>
    [Test]
    public void ThePromiseOfImportValueBelongsToTheRealmOfTheFunction()
    {
        var engine = CreateEngine();
        engine.Modules.Add("m", "export const x = 1;");
        engine.Execute("""
            const promise = other.ShadowRealm.prototype.importValue.call(new ShadowRealm(), 'm', 'x');
            let imported;
            promise.then(value => { imported = value; });
            """);
        engine.Evaluate("[Object.getPrototypeOf(promise) === other.Promise.prototype, imported].join()").AsString().Should().Be("true,1");
    }

    /// <summary>
    /// The settled objects of <c>Promise.allSettled</c> are made in a job, which runs in the realm of its handler.
    /// </summary>
    [Test]
    public void TheEntriesOfAllSettledBelongToTheRealmOfTheFunction()
    {
        var engine = CreateEngine();
        engine.Execute("""
            const realms = [];
            other.Promise.allSettled.call(Promise, [Promise.resolve(1), Promise.reject(2)]).then(entries => {
                for (const entry of entries) {
                    realms.push(Object.getPrototypeOf(entry) === other.Object.prototype);
                }
            });
            """);
        engine.Evaluate("realms.join()").AsString().Should().Be("true,true");
    }

    /// <summary>
    /// A <c>then</c> of the script calls the functions at once, so no job decides which realm runs.
    /// </summary>
    [Test]
    public void TheEntriesOfAllSettledBelongToTheRealmOfTheFunctionWithoutAJob()
    {
        var engine = CreateEngine();
        engine.Execute("""
            const realms = [];
            class Immediate extends Promise { }
            Immediate.resolve = value => ({ then(fulfilled, rejected) { (value === 1 ? fulfilled : rejected)(value); } });
            other.Promise.allSettled.call(Immediate, [1, 2]).then(entries => {
                for (const entry of entries) {
                    realms.push(entry.status, Object.getPrototypeOf(entry) === other.Object.prototype);
                }
            });
            """);
        engine.Evaluate("realms.join()").AsString().Should().Be("fulfilled,true,rejected,true");
    }

    /// <summary>
    /// The Date constructor (<a href="https://tc39.es/ecma262/#sec-date">steps 4 and 6</a>) takes the prototype from
    /// NewTarget for every kind of argument. It used to ignore it for a string and for another Date.
    /// </summary>
    [TestCase("")]
    [TestCase("0")]
    [TestCase("'2020-01-02'")]
    [TestCase("new Date(0)")]
    [TestCase("new Derived(0)")]
    [TestCase("Object('2020-01-02')")]
    [TestCase("2020, 1")]
    public void ADerivedDateIsAnInstanceOfItsClass(string arguments)
    {
        new Engine().Evaluate($$"""
            class Derived extends Date { }
            const derived = new Derived({{arguments}});
            const plain = new Date({{arguments}});
            [derived instanceof Derived, Object.getPrototypeOf(plain) === Date.prototype, Math.abs(derived - plain) < 60000].join()
            """).AsString().Should().Be("true,true,true");
    }

    private static string Quote(string text) => "`" + text.Replace("\\", "\\\\").Replace("`", "\\`") + "`";
}
