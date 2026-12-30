#nullable enable

using System.Collections;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime.Interop;

/// <summary>
/// A wrapped CLR collection's <c>@@iterator</c> hands script an iterator over a host enumerator, and the host enumerator
/// has to be disposed exactly once, however the iteration ends (sebastienros/jint#4410).
/// <para>
/// <a href="https://tc39.es/ecma262/#sec-iteratorclose">IteratorClose</a> runs only when the consumer leaves early, and
/// a built-in iterator has no <c>return</c> for it to call, so the CLR iterator's native close is what disposes. Two
/// gaps remained. A dictionary's iterator had no native close at all, so leaving a loop over a wrapped dictionary
/// early never disposed the key sequence, nor the host's own key enumerator inside it. And an iterator that ran to the
/// end was never closed, which is right for the specification and wrong for the host: a C# <c>foreach</c> disposes
/// its enumerator when <c>MoveNext</c> answers <see langword="false"/>, and an enumerator over a reader or a lock
/// releases it in <c>Dispose</c>. A C# iterator method cannot show that second gap, since running off its end runs its
/// <c>finally</c> without a <c>Dispose</c>; a hand-written enumerator counting its <c>Dispose</c> calls does.
/// </para>
/// <para>
/// Node has no counterpart. The values each consumer answers are what it answers in Node 26 over an array of the
/// same elements.
/// </para>
/// </summary>
public class ClrEnumeratorDisposalTests
{
    private const string RunToTheEndHarness = """
        // Consumers that run the iterator over `items` (1, 2, 3) until it reports done.
        const consume = {
            forOf: function () { const out = []; for (const x of items) { out.push(x); } return out.join(','); },
            spread: function () { return [...items].join(','); },
            arrayFrom: function () { return Array.from(items).join(','); },
            destructurePastTheEnd: function () { const [a, b, c, d] = items; return [a, b, c, String(d)].join(','); },
            restElement: function () { const [a, ...rest] = items; return a + '|' + rest.join(','); },
            setConstructor: function () { return [...new Set(items)].join(','); },
            generatorYieldStar: function () { function* g() { yield* items; } return [...g()].join(','); },
            iteratorHelper: function () { return Iterator.from(items).map(function (x) { return x * 10; }).toArray().join(','); },
            nextPastTheEnd: function () {
                const it = items[Symbol.iterator]();
                const out = [];
                for (let i = 0; i < 5; i++) { const r = it.next(); out.push(r.done ? 'done' : r.value); }
                return out.join(',');
            },
            forAwait: async function () { const out = []; for await (const x of items) { out.push(x); } return out.join(','); },
            asyncGeneratorForAwait: async function () {
                async function* g() { for await (const x of items) { yield x; } }
                const out = [];
                for await (const x of g()) { out.push(x); }
                return out.join(',');
            },
            asyncGeneratorYieldStar: async function () {
                async function* g() { yield* items; }
                const out = [];
                for await (const x of g()) { out.push(x); }
                return out.join(',');
            },
            fromAsync: async function () { return (await Array.fromAsync(items)).join(','); },
            fromAsyncMapped: async function () { return (await Array.fromAsync(items, function (x) { return x * 10; })).join(','); }
        };
        """;

    /// <summary>
    /// Every consumer that runs a wrapped enumerable's iterator to the end leaves its enumerator disposed, once, and
    /// nothing steps it afterwards: the <c>next()</c> calls past the end answer done without reaching it.
    /// </summary>
    [TestCase("forOf", "1,2,3")]
    [TestCase("spread", "1,2,3")]
    [TestCase("arrayFrom", "1,2,3")]
    [TestCase("destructurePastTheEnd", "1,2,3,undefined")]
    [TestCase("restElement", "1|2,3")]
    [TestCase("setConstructor", "1,2,3")]
    [TestCase("generatorYieldStar", "1,2,3")]
    [TestCase("iteratorHelper", "10,20,30")]
    [TestCase("nextPastTheEnd", "1,2,3,done,done")]
    [TestCase("forAwait", "1,2,3")]
    [TestCase("asyncGeneratorForAwait", "1,2,3")]
    [TestCase("asyncGeneratorYieldStar", "1,2,3")]
    [TestCase("fromAsync", "1,2,3")]
    [TestCase("fromAsyncMapped", "10,20,30")]
    public void AnEnumeratorThatRunsToTheEndIsDisposed(string consumer, string expected)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate(RunToTheEndHarness + "\n" + $"consume.{consumer}()").UnwrapIfPromise().AsString().Should().Be(expected);
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// Array.fromAsync over an <c>@@asyncIterator</c> that answers the CLR iterator itself, whose mapper throws: the
    /// close finds no <c>return</c> to call (<a href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</a>
    /// step 4.b), and still has to reach the CLR iterator's native close, as a <c>for await</c> loop's does. The
    /// untouched and the replaced <c>%ArrayIteratorPrototype%.next</c> make the record the CLR iterator itself and an
    /// ObjectIterator over it.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void ArrayFromAsyncWhoseMapperThrowsDisposesTheClrIteratorAnAsyncIteratorAnswered(bool replaceNext)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate($$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                const original = proto.next;
                if ({{(replaceNext ? "true" : "false")}}) { proto.next = function () { return original.call(this); }; }
                try {
                    await Array.fromAsync({ [Symbol.asyncIterator]() { return items[Symbol.iterator](); } }, function () { throw 'M'; });
                    return 'no throw';
                } catch (e) {
                    return 'caught:' + e;
                } finally {
                    proto.next = original;
                }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("caught:M");
        items.Disposals.Should().Be(1);
    }

    private const string ScriptReturnHarness = """
        // Ways of leaving the CLR iterator `it` (or one `items` hands out) early: the sync closes, yield* handed a throw()
        // it has no `throw` for, a for await whose @@asyncIterator answers `it`, a for await over `items` itself, which
        // goes through the CreateAsyncFromSyncIterator wrapper, Array.fromAsync whose mapping function throws, and the
        // async iterator helpers over `it`: take at its limit, some finishing early, a mapper that throws, and a
        // helper's return().
        const leaveEarly = {
            forOfBreak: function () { for (const x of it) { break; } return 'done'; },
            forOfThrow: function () { try { for (const x of it) { throw 'E'; } } catch (e) { if (e !== 'E') { throw e; } return 'caught:E'; } },
            destructure: function () { const [a] = it; return String(a); },
            yieldStarThrow: function () { const g = (function* () { yield* it; })(); g.next(); g.throw('T'); },
            asyncIteratorBreak: async function () { for await (const x of { [Symbol.asyncIterator]() { return it; } }) { break; } return 'done'; },
            asyncIteratorThrow: async function () {
                try { for await (const x of { [Symbol.asyncIterator]() { return it; } }) { throw 'E'; } } catch (e) { if (e !== 'E') { throw e; } return 'caught:E'; }
            },
            forAwaitBreak: async function () { for await (const x of items) { break; } return 'done'; },
            fromAsyncMapperThrows: async function () { await Array.fromAsync(items, function () { throw 'M'; }); },
            asyncYieldStarThrow: async function () {
                const g = (async function* () { yield* { [Symbol.asyncIterator]() { return it; } }; })();
                await g.next();
                await g.throw('T');
            },
            helperTakeAtLimit: async function () { await AsyncIterator.prototype.take.call(it, 0).next(); return 'done'; },
            helperSomeStops: async function () { return String(await AsyncIterator.prototype.some.call(it, () => true)); },
            helperMapperThrows: async function () { await AsyncIterator.prototype.map.call(it, () => { throw 'M'; }).next(); },
            helperReturn: async function () { const h = AsyncIterator.prototype.map.call(it, x => x); await h.next(); await h.return(); return 'done'; }
        };
        """;

    /// <summary>
    /// A <c>return</c> the script gives a CLR collection's iterator, as its own property or on
    /// <c>%ArrayIteratorPrototype%</c>, is what <a href="https://tc39.es/ecma262/#sec-iteratorclose">IteratorClose</a>
    /// and <a href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</a> call, and the enumerator is
    /// still disposed, once, after it - whatever the <c>return</c> does, a throw and a non-object answer included
    /// (sebastienros/jint#4406). Jint used to dispose without reading <c>return</c> at all. An asynchronous close
    /// disposes once what the <c>return</c> answered has settled. <c>null</c> is no method, and the native close
    /// disposes in its place, as before. The async iterator helpers close through the same AsyncIteratorClose
    /// (sebastienros/jint#4500); a helper's <c>return()</c> did not dispose at all before it. The outcomes are Node 26's for an array iterator given the same
    /// <c>return</c>: a loop left by <c>break</c> propagates what <c>return</c> throws, and a <c>TypeError</c> for a
    /// non-object answer, while a loop left by a throw keeps its own throw.
    /// </summary>
    [TestCase("forOfBreak", "own", "ok", "done", 1)]
    [TestCase("forOfBreak", "own", "throws", "threw:R", 1)]
    [TestCase("forOfBreak", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("forOfBreak", "prototype", "ok", "done", 1)]
    [TestCase("forOfBreak", "null", "ok", "done", 0)]
    [TestCase("forOfThrow", "own", "ok", "caught:E", 1)]
    [TestCase("forOfThrow", "own", "throws", "caught:E", 1)]
    [TestCase("forOfThrow", "own", "nonObject", "caught:E", 1)]
    [TestCase("destructure", "own", "ok", "1", 1)]
    [TestCase("destructure", "own", "throws", "threw:R", 1)]
    [TestCase("destructure", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("yieldStarThrow", "own", "ok", "threw:TypeError", 1)]
    [TestCase("yieldStarThrow", "own", "throws", "threw:R", 1)]
    [TestCase("yieldStarThrow", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("yieldStarThrow", "null", "ok", "threw:TypeError", 0)]
    [TestCase("asyncIteratorBreak", "own", "ok", "done", 1)]
    [TestCase("asyncIteratorBreak", "own", "throws", "threw:R", 1)]
    [TestCase("asyncIteratorBreak", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("asyncIteratorBreak", "prototype", "ok", "done", 1)]
    [TestCase("asyncIteratorBreak", "null", "ok", "done", 0)]
    [TestCase("asyncIteratorThrow", "own", "ok", "caught:E", 1)]
    [TestCase("asyncIteratorThrow", "own", "throws", "caught:E", 1)]
    [TestCase("asyncIteratorThrow", "own", "nonObject", "caught:E", 1)]
    [TestCase("forAwaitBreak", "prototype", "ok", "done", 1)]
    [TestCase("forAwaitBreak", "prototype", "throws", "threw:R", 1)]
    [TestCase("forAwaitBreak", "prototype", "nonObject", "threw:TypeError", 1)]
    [TestCase("forAwaitBreak", "null", "ok", "done", 0)]
    [TestCase("fromAsyncMapperThrows", "prototype", "ok", "threw:M", 1)]
    [TestCase("fromAsyncMapperThrows", "null", "ok", "threw:M", 0)]
    [TestCase("asyncYieldStarThrow", "own", "ok", "threw:TypeError", 1)]
    [TestCase("asyncYieldStarThrow", "own", "throws", "threw:R", 1)]
    [TestCase("asyncYieldStarThrow", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("asyncYieldStarThrow", "prototype", "ok", "threw:TypeError", 1)]
    [TestCase("asyncYieldStarThrow", "null", "ok", "threw:TypeError", 0)]
    [TestCase("helperTakeAtLimit", "own", "ok", "done", 1)]
    [TestCase("helperTakeAtLimit", "own", "throws", "threw:R", 1)]
    [TestCase("helperTakeAtLimit", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("helperTakeAtLimit", "prototype", "ok", "done", 1)]
    [TestCase("helperTakeAtLimit", "null", "ok", "done", 0)]
    [TestCase("helperSomeStops", "own", "ok", "true", 1)]
    [TestCase("helperSomeStops", "own", "throws", "threw:R", 1)]
    [TestCase("helperSomeStops", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("helperSomeStops", "prototype", "ok", "true", 1)]
    [TestCase("helperSomeStops", "null", "ok", "true", 0)]
    [TestCase("helperMapperThrows", "own", "ok", "threw:M", 1)]
    [TestCase("helperMapperThrows", "own", "throws", "threw:M", 1)]
    [TestCase("helperMapperThrows", "own", "nonObject", "threw:M", 1)]
    [TestCase("helperMapperThrows", "prototype", "ok", "threw:M", 1)]
    [TestCase("helperMapperThrows", "null", "ok", "threw:M", 0)]
    [TestCase("helperReturn", "own", "ok", "done", 1)]
    [TestCase("helperReturn", "own", "throws", "threw:R", 1)]
    [TestCase("helperReturn", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("helperReturn", "prototype", "ok", "done", 1)]
    [TestCase("helperReturn", "null", "ok", "done", 0)]
    public void AScriptReturnOnAClrIteratorIsCalledAndTheEnumeratorStillDisposed(string way, string where, string kind, string expected, int calls)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate(ScriptReturnHarness + "\n" + $$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                let calls = 0;
                const returns = {
                    ok: function () { calls++; return {}; },
                    throws: function () { calls++; throw 'R'; },
                    nonObject: function () { calls++; return 1; }
                };
                globalThis.it = items[Symbol.iterator]();
                if ('{{where}}' === 'own') { it.return = returns.{{kind}}; }
                else if ('{{where}}' === 'prototype') { proto.return = returns.{{kind}}; }
                else { it.return = null; }
                let outcome;
                try { outcome = String(await leaveEarly.{{way}}()); }
                catch (e) { outcome = 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
                finally { delete proto.return; }
                return outcome + ' ' + calls;
            })()
            """).UnwrapIfPromise().AsString().Should().Be(expected + " " + calls);

        // `it` itself is closed by every way but the two over `items`, which close an iterator of their own; neither
        // leaves the enumerator it holds undisposed.
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The enumerator is disposed after the script's <c>return</c>, and a host <c>Dispose</c> that throws then is
    /// swallowed exactly when a throw is already leaving the close (IteratorClose step 5,
    /// https://tc39.es/ecma262/#sec-iteratorclose): the loop's own throw, what the <c>return</c> threw, or the
    /// <c>TypeError</c> for its non-object answer. A <c>return</c> that completes normally under a <c>break</c> leaves
    /// the host's exception as the result, as the native close alone does.
    /// </summary>
    [TestCase("forOfBreak", "ok", "dispose failed")]
    [TestCase("forOfBreak", "throws", "threw:R")]
    [TestCase("forOfBreak", "nonObject", "threw:TypeError")]
    [TestCase("forOfThrow", "throws", "caught:E")]
    [TestCase("destructure", "throws", "threw:R")]
    [TestCase("asyncIteratorBreak", "throws", "threw:R")]
    [TestCase("asyncIteratorBreak", "nonObject", "threw:TypeError")]
    [TestCase("asyncIteratorThrow", "ok", "caught:E")]
    [TestCase("asyncYieldStarThrow", "ok", "threw:TypeError")]
    [TestCase("asyncYieldStarThrow", "throws", "threw:R")]
    [TestCase("asyncYieldStarThrow", "nonObject", "threw:TypeError")]
    [TestCase("helperTakeAtLimit", "ok", "dispose failed")]
    [TestCase("helperTakeAtLimit", "throws", "threw:R")]
    [TestCase("helperTakeAtLimit", "nonObject", "threw:TypeError")]
    [TestCase("helperMapperThrows", "ok", "threw:M")]
    public void AHostDisposeThatThrowsAfterAScriptReturnDoesNotReplaceAThrowThatIsLeaving(string way, string kind, string expected)
    {
        var items = new FaultingEnumerable("dispose");
        var engine = new Engine();
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, ScriptReturnHarness + "\n" + $$"""
            (async function () {
                const returns = {
                    ok: function () { return {}; },
                    throws: function () { throw 'R'; },
                    nonObject: function () { return 1; }
                };
                globalThis.it = items[Symbol.iterator]();
                it.return = returns.{{kind}};
                try { return String(await leaveEarly.{{way}}()); }
                catch (e) { return 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
            })()
            """).Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    private const string HostFailureHarness = """
        // Ways an async iterator helper or a consuming method meets a host exception from the enumerator behind
        // `items`. Its Dispose: take at its limit, and some, every and find stopping early, with no `return` and after
        // a script one. Its MoveNext on the second step: filter, drop, toArray and some take that step inside a promise
        // reaction, and map's is a next() the script calls, which must answer a rejected promise. flatMap's inner step,
        // inside the reaction to the mapper's answer, steps an iterator `items` handed out that has taken its first step
        // already, so the source it closes records its calls in `trace`.
        const trace = [];
        const meet = {
            takeAtLimit: () => AsyncIterator.prototype.take.call(items[Symbol.iterator](), 0).next(),
            someStops: () => AsyncIterator.prototype.some.call(items[Symbol.iterator](), () => true),
            everyStops: () => AsyncIterator.prototype.every.call(items[Symbol.iterator](), () => false),
            findStops: () => AsyncIterator.prototype.find.call(items[Symbol.iterator](), () => true),
            someStopsAfterAReturn: () => {
                const it = items[Symbol.iterator]();
                it.return = function () { return {}; };
                return AsyncIterator.prototype.some.call(it, () => true);
            },
            filterSecondStep: () => AsyncIterator.prototype.filter.call(items[Symbol.iterator](), () => false).next(),
            dropSecondStep: () => AsyncIterator.prototype.drop.call(items[Symbol.iterator](), 1).next(),
            toArraySecondStep: () => AsyncIterator.prototype.toArray.call(items[Symbol.iterator]()),
            someSecondStep: () => AsyncIterator.prototype.some.call(items[Symbol.iterator](), () => false),
            mapSecondNext: async () => {
                const h = AsyncIterator.prototype.map.call(items[Symbol.iterator](), x => x);
                await h.next();
                let p;
                try { p = h.next(); } catch (e) { return 'next() threw:' + e.name; }
                return p;
            },
            flatMapInnerStep: () => {
                const it = items[Symbol.iterator]();
                it.next();
                const outer = {
                    next() { trace.push('outer.next'); return Promise.resolve({ value: 1, done: false }); },
                    return() { trace.push('outer.return'); return {}; }
                };
                return AsyncIterator.prototype.flatMap.call(outer, () => it).next();
            }
        };
        """;

    /// <summary>
    /// A host exception from the enumerator a helper or a consuming method is using: its <c>Dispose</c> when the close
    /// releases it, and its <c>MoveNext</c> on a later step. Under <c>CatchClrExceptions</c> it is converted and rejects
    /// the promise the helper or the method answered, as a JavaScript throw at the same point does. Most of those steps
    /// run in a promise reaction with no capability to reject, so the conversion used to reach no one and the promise
    /// stayed pending. The rest, <c>take</c> at its limit, a close after a script <c>return</c> and <c>map</c>'s
    /// <c>next()</c>, let the exception reach the host unconverted. Without the handler it propagates to
    /// the host as it is, as a <c>for</c>-<c>of</c> left by <c>break</c> propagates a throwing <c>Dispose</c>
    /// (sebastienros/jint#4500). The enumerator is disposed once either way.
    /// </summary>
    [TestCase("dispose", "takeAtLimit", true, "rejected:Error")]
    [TestCase("dispose", "someStops", true, "rejected:Error")]
    [TestCase("dispose", "everyStops", true, "rejected:Error")]
    [TestCase("dispose", "findStops", true, "rejected:Error")]
    [TestCase("dispose", "someStopsAfterAReturn", true, "rejected:Error")]
    [TestCase("moveNext", "filterSecondStep", true, "rejected:Error")]
    [TestCase("moveNext", "dropSecondStep", true, "rejected:Error")]
    [TestCase("moveNext", "toArraySecondStep", true, "rejected:Error")]
    [TestCase("moveNext", "someSecondStep", true, "rejected:Error")]
    [TestCase("moveNext", "mapSecondNext", true, "rejected:Error")]
    [TestCase("moveNext", "flatMapInnerStep", true, "rejected:Error|outer.next,outer.return")]
    [TestCase("dispose", "takeAtLimit", false, "dispose failed")]
    [TestCase("dispose", "someStops", false, "dispose failed")]
    [TestCase("dispose", "everyStops", false, "dispose failed")]
    [TestCase("dispose", "findStops", false, "dispose failed")]
    [TestCase("dispose", "someStopsAfterAReturn", false, "dispose failed")]
    [TestCase("moveNext", "filterSecondStep", false, "step failed")]
    [TestCase("moveNext", "dropSecondStep", false, "step failed")]
    [TestCase("moveNext", "toArraySecondStep", false, "step failed")]
    [TestCase("moveNext", "someSecondStep", false, "step failed")]
    [TestCase("moveNext", "mapSecondNext", false, "step failed")]
    [TestCase("moveNext", "flatMapInnerStep", false, "step failed")]
    public void AHostExceptionFromTheEnumeratorReachesTheHelpersPromise(string fault, string way, bool catchClrExceptions, string expected)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine(options =>
        {
            if (catchClrExceptions)
            {
                options.CatchClrExceptions();
            }
        });
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, HostFailureHarness + "\n" + $$"""
            (async function () {
                let outcome;
                try { outcome = 'resolved:' + JSON.stringify(await meet.{{way}}()); }
                catch (e) { outcome = 'rejected:' + (e instanceof Error ? e.name : String(e)); }
                return trace.length === 0 ? outcome : outcome + '|' + trace.join(',');
            })()
            """).Should().Be(expected);
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// A host link on the iterator's chain whose own read of <c>return</c> throws: GetMethod's throw is IteratorClose's
    /// step 3, so a close under a throw completion keeps the loop's own throw (step 5), one under <c>break</c>
    /// propagates the host's, and the enumerator is disposed either way. The cached lookup never asks such a link
    /// itself, so the read happens inside the close, where both rules apply; asked first, its throw would have left
    /// before the close and skipped the release.
    /// </summary>
    [TestCase("for (const x of items) { throw 'E'; }", "caught:E")]
    [TestCase("const target = { set x(v) { throw 'E'; } }; [target.x] = items;", "caught:E")]
    [TestCase("for (const x of items) { break; }", "caught:TypeError")]
    public void AHostLinkWhoseReturnReadThrowsStillLetsTheEnumeratorBeDisposed(string loop, string expected)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.SetValue("link", new ThrowingReturnProbe(engine));

        engine.Evaluate($$"""
            const AIP = Object.getPrototypeOf([].values());
            const IP = Object.getPrototypeOf(AIP);
            Object.setPrototypeOf(link, Object.prototype);
            Object.setPrototypeOf(AIP, link);
            let outcome;
            try { {{loop}} outcome = 'no throw'; }
            catch (e) { outcome = 'caught:' + (typeof e === 'string' ? e : e.constructor.name); }
            finally { Object.setPrototypeOf(AIP, IP); }
            outcome;
            """).AsString().Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    // A host object whose own read of `return` throws a TypeError.
    private sealed class ThrowingReturnProbe(Engine engine) : Jint.Native.Object.ObjectInstance(engine)
    {
        public override Jint.Runtime.Descriptors.PropertyDescriptor GetOwnProperty(JsValue property)
        {
            if (property.IsString() && string.Equals(property.ToString(), "return", StringComparison.Ordinal))
            {
                Jint.Runtime.Throw.TypeError(_engine.Realm, "the return probe failed");
            }

            return base.GetOwnProperty(property);
        }
    }

    /// <summary>
    /// yield* in an async generator handed a <c>throw()</c> its delegate has no <c>throw</c> for closes the delegate
    /// (https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation) before it throws its
    /// <c>TypeError</c>. A CLR collection's iterator answered by a script <c>@@asyncIterator</c> has no <c>return</c>,
    /// so its native close is what disposes the enumerator, and that close was never reached (sebastienros/jint#4406).
    /// </summary>
    [Test]
    public void AnAsyncYieldStarThatClosesAClrIteratorWithoutAReturnDisposesIt()
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate("""
            (async function () {
                const it = items[Symbol.iterator]();
                const g = (async function* () { yield* { [Symbol.asyncIterator]() { return it; } }; })();
                await g.next();
                try { await g.throw('T'); return 'no throw'; } catch (e) { return e.constructor.name; }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("TypeError");
        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// An asynchronous close disposes the enumerator once what the script's <c>return</c> answered has settled
    /// (<a href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</a> step 4.d), so a <c>return</c>
    /// still using the iterator until its promise settles finds it whole. A <c>for await</c> left by <c>break</c> is the
    /// control. <c>yield*</c> handed a <c>throw()</c> its delegate has no <c>throw</c> for awaited nothing and disposed at
    /// the call (sebastienros/jint#4498).
    /// </summary>
    [TestCase("forAwaitBreak", "pending 0 done settled 1")]
    [TestCase("asyncYieldStarThrow", "pending 0 TypeError settled 1")]
    public void AnAsynchronousCloseDisposesTheEnumeratorOnceTheReturnHasSettled(string way, string expected)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.SetValue("disposals", new Func<int>(() => items.Disposals));

        engine.Evaluate($$"""
            (async function () {
                const it = items[Symbol.iterator]();
                let settle;
                it.return = function () { return new Promise(function (resolve) { settle = resolve; }); };
                const operand = { [Symbol.asyncIterator]() { return it; } };
                const leave = {
                    forAwaitBreak: async function () { for await (const x of operand) { break; } return 'done'; },
                    asyncYieldStarThrow: async function () {
                        const g = (async function* () { yield* operand; })();
                        await g.next();
                        await g.throw('T');
                        return 'no throw';
                    }
                };
                const p = leave.{{way}}().catch(function (e) { return e.constructor.name; });
                for (let i = 0; i < 10; i++) { await null; }
                const out = [settle ? 'pending ' + disposals() : 'return not called'];
                settle({});
                out.push(await p);
                out.push('settled ' + disposals());
                return out.join(' ');
            })()
            """).UnwrapIfPromise().AsString().Should().Be(expected);
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    private const string YieldStarReturnHarness = """
        // A generator of each kind suspended in yield* over `operand`, resumed with return('R'): what that answered.
        const returnFrom = {
            sync: async function (operand) {
                const g = (function* () { yield* operand; })();
                g.next();
                const r = g.return('R');
                return r.value + ',' + r.done;
            },
            async: async function (operand) {
                const g = (async function* () { yield* operand; })();
                await g.next();
                const r = await g.return('R');
                return r.value + ',' + r.done;
            }
        };

        // The delegates: `items` itself, a CLR iterator it handed out, and (async only) a script @@asyncIterator
        // answering that iterator, which the async yield* steps as its record. The second and third take an own `return`.
        function operandFor(name) {
            if (name === 'items') { return { operand: items, it: null }; }
            const it = items[Symbol.iterator]();
            return { operand: name === 'it' ? it : { [Symbol.asyncIterator]() { return it; } }, it: it };
        }
        """;

    /// <summary>
    /// A generator suspended in <c>yield*</c> and resumed with <c>return()</c> forwards the return to the delegate
    /// (https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation step 7.c): it calls
    /// the delegate's <c>return</c>, or with none completes with the value it was sent. Either way the delegation is
    /// over, and a CLR collection's iterator disposes its enumerator, once, whatever the script's <c>return</c> did - a
    /// throw and a non-object answer included (sebastienros/jint#4429). The sync and async paths both left it
    /// undisposed. An async generator over <c>items</c> itself goes through the CreateAsyncFromSyncIterator wrapper,
    /// whose own <c>return</c> disposed an iterator that has none, so its <c>none</c> row is the control. The outcomes
    /// are Node 26's for an array iterator given the same <c>return</c>.
    /// </summary>
    [TestCase("sync", "items", "none", "ok", "R,true", 0)]
    [TestCase("sync", "items", "prototype", "ok", "r:R,true", 1)]
    [TestCase("sync", "items", "prototype", "throws", "threw:X", 1)]
    [TestCase("sync", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [TestCase("sync", "it", "none", "ok", "R,true", 0)]
    [TestCase("sync", "it", "own", "ok", "r:R,true", 1)]
    [TestCase("sync", "it", "own", "throws", "threw:X", 1)]
    [TestCase("sync", "it", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "items", "none", "ok", "R,true", 0)]
    [TestCase("async", "items", "prototype", "ok", "r:R,true", 1)]
    [TestCase("async", "items", "prototype", "throws", "threw:X", 1)]
    [TestCase("async", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "it", "own", "ok", "r:R,true", 1)]
    [TestCase("async", "it", "own", "throws", "threw:X", 1)]
    [TestCase("async", "asyncIterable", "none", "ok", "R,true", 0)]
    [TestCase("async", "asyncIterable", "own", "ok", "r:R,true", 1)]
    [TestCase("async", "asyncIterable", "own", "throws", "threw:X", 1)]
    [TestCase("async", "asyncIterable", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "asyncIterable", "prototype", "ok", "r:R,true", 1)]
    public void ReturningFromAGeneratorSuspendedInYieldStarDisposesTheEnumerator(
        string kind, string operand, string where, string returnKind, string expected, int calls)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate(YieldStarReturnHarness + "\n" + $$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                let calls = 0;
                const returns = {
                    ok: function (v) { calls++; return { value: 'r:' + v, done: true }; },
                    throws: function () { calls++; throw 'X'; },
                    nonObject: function () { calls++; return 1; }
                };
                const delegate = operandFor('{{operand}}');
                if ('{{where}}' === 'own') { delegate.it.return = returns.{{returnKind}}; }
                else if ('{{where}}' === 'prototype') { proto.return = returns.{{returnKind}}; }
                let outcome;
                try { outcome = String(await returnFrom.{{kind}}(delegate.operand)); }
                catch (e) { outcome = 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
                finally { delete proto.return; }
                return outcome + ' ' + calls;
            })()
            """).UnwrapIfPromise().AsString().Should().Be(expected + " " + calls);
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// A delegate's <c>return</c> that answers not done keeps the delegation going (step 7.c.ix-x): the generator yields
    /// what it answered and its next <c>next()</c> steps the same iterator, which Node 26 shows for an array. So the
    /// enumerator is not disposed then, only when the delegation runs it out.
    /// </summary>
    [TestCase("sync", "items")]
    [TestCase("async", "items")]
    [TestCase("async", "asyncIterable")]
    public void ADelegateReturnThatAnswersNotDoneLeavesTheEnumeratorToTheDelegation(string kind, string operand)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.SetValue("disposals", new Func<int>(() => items.Disposals));

        engine.Evaluate(YieldStarReturnHarness + "\n" + $$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                proto.return = function (v) { return { value: 'r:' + v, done: false }; };
                try {
                    const delegate = operandFor('{{operand}}').operand;
                    const g = '{{kind}}' === 'sync'
                        ? (function* () { yield* delegate; return 'end'; })()
                        : (async function* () { yield* delegate; return 'end'; })();
                    const out = [];
                    const show = function (r) { out.push(r.value + ':' + r.done); };
                    show(await g.next());
                    show(await g.return('R'));
                    out.push('disposed ' + disposals());
                    show(await g.next());
                    show(await g.next());
                    show(await g.next());
                    return out.join(' ');
                } finally {
                    delete proto.return;
                }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("1:false r:R:false disposed 0 2:false 3:false end:true");
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The delegate's <c>return</c> throws into a <c>catch</c> around the <c>yield*</c>: the delegation is over, the
    /// enumerator is disposed once, and the body goes on, yielding from the <c>catch</c> and after it as Node 26 does for
    /// an array.
    /// </summary>
    [TestCase("sync")]
    [TestCase("async")]
    public void AReturnThatThrowsIntoACatchAroundYieldStarEndsTheDelegation(string kind)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate($$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                proto.return = function () { throw 'X'; };
                try {
                    const g = '{{kind}}' === 'sync'
                        ? (function* () { try { yield* items; } catch (e) { yield 'caught:' + e; } yield 'after'; })()
                        : (async function* () {
                            try { yield* { [Symbol.asyncIterator]() { return items[Symbol.iterator](); } }; } catch (e) { yield 'caught:' + e; }
                            yield 'after';
                        })();
                    const out = [];
                    const show = function (r) { out.push(r.value + ':' + r.done); };
                    show(await g.next());
                    show(await g.return('R'));
                    show(await g.next());
                    show(await g.next());
                    return out.join(' ');
                } finally {
                    delete proto.return;
                }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("1:false caught:X:false after:false undefined:true");
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// A host <c>Dispose</c> that throws as the delegation ends is swallowed exactly when a throw is already leaving the
    /// <c>yield*</c>: what the delegate's <c>return</c> threw, or the <c>TypeError</c> for its non-object answer. A
    /// delegation that ends with the return completion leaves the host's exception as the result, as a <c>for</c>-<c>of</c>
    /// left by <c>break</c> does. The async generator over <c>items</c> itself is the control: the wrapper's own
    /// <c>return</c> disposes there.
    /// </summary>
    [TestCase("sync", "items", "none", "ok", "dispose failed")]
    [TestCase("sync", "it", "own", "ok", "dispose failed")]
    [TestCase("sync", "it", "own", "throws", "threw:X")]
    [TestCase("sync", "it", "own", "nonObject", "threw:TypeError")]
    [TestCase("async", "items", "none", "ok", "dispose failed")]
    [TestCase("async", "asyncIterable", "none", "ok", "dispose failed")]
    [TestCase("async", "asyncIterable", "own", "ok", "dispose failed")]
    [TestCase("async", "asyncIterable", "own", "throws", "threw:X")]
    [TestCase("async", "asyncIterable", "own", "nonObject", "threw:TypeError")]
    public void AHostDisposeThatThrowsAsAYieldStarReturnEndsDoesNotReplaceAThrowThatIsLeaving(
        string kind, string operand, string where, string returnKind, string expected)
    {
        var items = new FaultingEnumerable("dispose");
        var engine = new Engine();
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, YieldStarReturnHarness + "\n" + $$"""
            (async function () {
                const returns = {
                    ok: function (v) { return { value: 'r:' + v, done: true }; },
                    throws: function () { throw 'X'; },
                    nonObject: function () { return 1; }
                };
                const delegate = operandFor('{{operand}}');
                if ('{{where}}' === 'own') { delegate.it.return = returns.{{returnKind}}; }
                try { return String(await returnFrom.{{kind}}(delegate.operand)); }
                catch (e) { return 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
            })()
            """).Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// The delegate's <c>return</c>, or the <c>done</c> getter of the object it answers, fails with an exception no script
    /// can catch: the statement limit trips inside it, or a host function it calls throws. That exception is what leaves
    /// <c>Evaluate</c>, and the delegation it ends still disposes the enumerator once, as IteratorClose does
    /// (sebastienros/jint#4429). An async generator reads <c>done</c> once the answer has settled, in a promise job; over
    /// <c>items</c> itself the CreateAsyncFromSyncIterator wrapper's <c>return</c> reads it inside the call.
    /// </summary>
    [TestCase("sync", "it", "own", "statementLimit")]
    [TestCase("sync", "it", "own", "host")]
    [TestCase("sync", "it", "own", "doneStatementLimit")]
    [TestCase("sync", "it", "own", "doneHost")]
    [TestCase("async", "asyncIterable", "own", "statementLimit")]
    [TestCase("async", "asyncIterable", "own", "host")]
    [TestCase("async", "asyncIterable", "own", "doneStatementLimit")]
    [TestCase("async", "asyncIterable", "own", "doneHost")]
    [TestCase("async", "items", "prototype", "statementLimit")]
    [TestCase("async", "items", "prototype", "host")]
    [TestCase("async", "items", "prototype", "doneStatementLimit")]
    [TestCase("async", "items", "prototype", "doneHost")]
    public void AReturnThatTripsAConstraintOrThrowsAHostExceptionStillDisposesTheEnumerator(
        string kind, string operand, string where, string returnKind)
    {
        var items = new CountingEnumerable();
        var engine = new Engine(options => options.LimitStatements(100_000));
        engine.SetValue("items", items);
        engine.SetValue("hostFail", new Action(() => throw new InvalidOperationException("host failed")));

        var thrown = Caught.Exception(() => engine.Evaluate(YieldStarReturnHarness + "\n" + $$"""
            (async function () {
                const returns = {
                    statementLimit: function () { let n = 0; for (;;) { n++; } },
                    host: function () { hostFail(); },
                    doneStatementLimit: function () { return { get done() { let n = 0; for (;;) { n++; } } }; },
                    doneHost: function () { return { get done() { hostFail(); return true; } }; }
                };
                const delegate = operandFor('{{operand}}');
                if ('{{where}}' === 'own') { delegate.it.return = returns.{{returnKind}}; }
                else { Object.getPrototypeOf([].values()).return = returns.{{returnKind}}; }
                return String(await returnFrom.{{kind}}(delegate.operand));
            })()
            """).UnwrapIfPromise());

        if (returnKind is "host" or "doneHost")
        {
            thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("host failed");
        }
        else
        {
            thrown.Should().BeOfType<Jint.Runtime.StatementsCountOverflowException>();
        }

        items.Disposals.Should().Be(1);
    }

    private const string YieldStarThrowHarness = YieldStarReturnHarness + """

        // A generator of each kind suspended in yield* over `operand`, resumed with throw('T'): what that answered.
        const throwInto = {
            sync: async function (operand) {
                const g = (function* () { return yield* operand; })();
                g.next();
                const r = g.throw('T');
                return r.value + ',' + r.done;
            },
            async: async function (operand) {
                const g = (async function* () { return yield* operand; })();
                await g.next();
                const r = await g.throw('T');
                return r.value + ',' + r.done;
            }
        };
        """;

    /// <summary>
    /// A generator suspended in <c>yield*</c> and resumed with <c>throw()</c> forwards the throw to the delegate's own
    /// <c>throw</c> (https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation step 7.b).
    /// An answer that is done ends the delegation with its value, and a throw or a non-object answer ends it by a throw;
    /// either way a CLR collection's iterator disposes its enumerator, once (sebastienros/jint#4440), as it does when a
    /// <c>return()</c> ends the delegation (sebastienros/jint#4429). Both kinds left it undisposed. With no <c>throw</c>
    /// the delegate is closed before the <c>TypeError</c> (step 7.b.iii), which disposed already: those rows are the
    /// controls. The outcomes are Node 26's for an array iterator given the same <c>throw</c>.
    /// </summary>
    [TestCase("sync", "items", "prototype", "ok", "t:T,true", 1)]
    [TestCase("sync", "items", "prototype", "throws", "threw:X", 1)]
    [TestCase("sync", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [TestCase("sync", "items", "none", "ok", "threw:TypeError", 0)]
    [TestCase("sync", "it", "own", "ok", "t:T,true", 1)]
    [TestCase("sync", "it", "own", "throws", "threw:X", 1)]
    [TestCase("sync", "it", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("sync", "it", "none", "ok", "threw:TypeError", 0)]
    [TestCase("async", "items", "prototype", "ok", "t:T,true", 1)]
    [TestCase("async", "items", "prototype", "throws", "threw:X", 1)]
    [TestCase("async", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "items", "none", "ok", "threw:TypeError", 0)]
    [TestCase("async", "it", "own", "ok", "t:T,true", 1)]
    [TestCase("async", "it", "own", "throws", "threw:X", 1)]
    [TestCase("async", "it", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "asyncIterable", "own", "ok", "t:T,true", 1)]
    [TestCase("async", "asyncIterable", "own", "throws", "threw:X", 1)]
    [TestCase("async", "asyncIterable", "own", "nonObject", "threw:TypeError", 1)]
    [TestCase("async", "asyncIterable", "none", "ok", "threw:TypeError", 0)]
    [TestCase("async", "asyncIterable", "prototype", "ok", "t:T,true", 1)]
    public void ThrowingIntoAGeneratorSuspendedInYieldStarDisposesTheEnumerator(
        string kind, string operand, string where, string throwKind, string expected, int calls)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate(YieldStarThrowHarness + "\n" + $$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                let calls = 0;
                const throws = {
                    ok: function (v) { calls++; return { value: 't:' + v, done: true }; },
                    throws: function () { calls++; throw 'X'; },
                    nonObject: function () { calls++; return 1; }
                };
                const delegate = operandFor('{{operand}}');
                if ('{{where}}' === 'own') { delegate.it.throw = throws.{{throwKind}}; }
                else if ('{{where}}' === 'prototype') { proto.throw = throws.{{throwKind}}; }
                let outcome;
                try { outcome = String(await throwInto.{{kind}}(delegate.operand)); }
                catch (e) { outcome = 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
                finally { delete proto.throw; }
                return outcome + ' ' + calls;
            })()
            """).UnwrapIfPromise().AsString().Should().Be(expected + " " + calls);
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// A delegate's <c>throw</c> that answers not done keeps the delegation going (step 7.b.ii.8): the generator yields
    /// what it answered and its next <c>next()</c> steps the same iterator, as Node 26 shows for an array. So the
    /// enumerator is not disposed then, only when the delegation runs it out.
    /// </summary>
    [TestCase("sync", "items")]
    [TestCase("async", "items")]
    [TestCase("async", "asyncIterable")]
    public void ADelegateThrowThatAnswersNotDoneLeavesTheEnumeratorToTheDelegation(string kind, string operand)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.SetValue("disposals", new Func<int>(() => items.Disposals));

        engine.Evaluate(YieldStarReturnHarness + "\n" + $$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                proto.throw = function (v) { return { value: 't:' + v, done: false }; };
                try {
                    const delegate = operandFor('{{operand}}').operand;
                    const g = '{{kind}}' === 'sync'
                        ? (function* () { yield* delegate; return 'end'; })()
                        : (async function* () { yield* delegate; return 'end'; })();
                    const out = [];
                    const show = function (r) { out.push(r.value + ':' + r.done); };
                    show(await g.next());
                    show(await g.throw('T'));
                    out.push('disposed ' + disposals());
                    show(await g.next());
                    show(await g.next());
                    show(await g.next());
                    return out.join(' ');
                } finally {
                    delete proto.throw;
                }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("1:false t:T:false disposed 0 2:false 3:false end:true");
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The delegate's <c>throw</c> throws into a <c>catch</c> around the <c>yield*</c>, inside a loop: the delegation is
    /// over and its enumerator disposed, and the loop's next evaluation of the same <c>yield*</c> iterates the collection
    /// again over an enumerator of its own (sebastienros/jint#4440). Jint resumed the first enumerator instead, from where
    /// the delegation had stopped, and never disposed it. Node 26 gives the same for an array.
    /// </summary>
    [TestCase("sync")]
    [TestCase("async")]
    public void AThrowThatEndsTheDelegationLetsTheSameYieldStarIterateTheCollectionAgain(string kind)
    {
        var items = new CountingEnumerable();
        var engine = new Engine();
        engine.SetValue("items", items);

        engine.Evaluate($$"""
            (async function () {
                const proto = Object.getPrototypeOf([].values());
                let thrown = 0;
                proto.throw = function () { thrown++; throw 'X'; };
                try {
                    const g = '{{kind}}' === 'sync'
                        ? (function* () { for (let i = 0; i < 2; i++) { try { yield* items; } catch (e) { yield 'caught:' + e; } } })()
                        : (async function* () {
                            for (let i = 0; i < 2; i++) {
                                try { yield* { [Symbol.asyncIterator]() { return items[Symbol.iterator](); } }; } catch (e) { yield 'caught:' + e; }
                            }
                        })();
                    const out = [];
                    const show = function (r) { out.push(r.value + ':' + r.done); };
                    show(await g.next());
                    show(await g.throw('T'));
                    for (let n = 0; n < 5; n++) { const r = await g.next(); show(r); if (r.done) { break; } }
                    return out.join(' ') + ' thrown ' + thrown;
                } finally {
                    delete proto.throw;
                }
            })()
            """).UnwrapIfPromise().AsString().Should().Be("1:false caught:X:false 1:false 2:false 3:false undefined:true thrown 1");
        items.Disposals.Should().Be(2);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// A host <c>Dispose</c> that throws as a forwarded <c>throw()</c> ends the delegation is swallowed exactly when a
    /// throw is already leaving the <c>yield*</c>: what the delegate's <c>throw</c> threw, or the <c>TypeError</c> for its
    /// non-object answer. A <c>throw</c> that answers done ends the delegation normally, and leaves the host's exception
    /// as the result, as a <c>return</c> that answers done does.
    /// </summary>
    [TestCase("sync", "it", "ok", "dispose failed")]
    [TestCase("sync", "it", "throws", "threw:X")]
    [TestCase("sync", "it", "nonObject", "threw:TypeError")]
    [TestCase("async", "asyncIterable", "ok", "dispose failed")]
    [TestCase("async", "asyncIterable", "throws", "threw:X")]
    [TestCase("async", "asyncIterable", "nonObject", "threw:TypeError")]
    public void AHostDisposeThatThrowsAsAYieldStarThrowEndsDoesNotReplaceAThrowThatIsLeaving(
        string kind, string operand, string throwKind, string expected)
    {
        var items = new FaultingEnumerable("dispose");
        var engine = new Engine();
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, YieldStarThrowHarness + "\n" + $$"""
            (async function () {
                const throws = {
                    ok: function (v) { return { value: 't:' + v, done: true }; },
                    throws: function () { throw 'X'; },
                    nonObject: function () { return 1; }
                };
                const delegate = operandFor('{{operand}}');
                delegate.it.throw = throws.{{throwKind}};
                try { return String(await throwInto.{{kind}}(delegate.operand)); }
                catch (e) { return 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
            })()
            """).Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// The delegate's <c>throw</c>, or the <c>done</c> getter of the object it answers, fails with an exception no script
    /// can catch: the statement limit trips inside it, or a host function it calls throws. That exception is what leaves
    /// <c>Evaluate</c>, and the delegation it ends still disposes the enumerator once, as a <c>return</c> failing the same
    /// way does. Over <c>items</c> in an async generator the CreateAsyncFromSyncIterator wrapper's <c>throw</c> calls the
    /// script's and reads <c>done</c> inside the call.
    /// </summary>
    [TestCase("sync", "it", "own", "statementLimit")]
    [TestCase("sync", "it", "own", "host")]
    [TestCase("sync", "it", "own", "doneStatementLimit")]
    [TestCase("sync", "it", "own", "doneHost")]
    [TestCase("async", "asyncIterable", "own", "statementLimit")]
    [TestCase("async", "asyncIterable", "own", "host")]
    [TestCase("async", "asyncIterable", "own", "doneStatementLimit")]
    [TestCase("async", "asyncIterable", "own", "doneHost")]
    [TestCase("async", "items", "prototype", "statementLimit")]
    [TestCase("async", "items", "prototype", "host")]
    [TestCase("async", "items", "prototype", "doneStatementLimit")]
    [TestCase("async", "items", "prototype", "doneHost")]
    public void AThrowThatTripsAConstraintOrThrowsAHostExceptionStillDisposesTheEnumerator(
        string kind, string operand, string where, string throwKind)
    {
        var items = new CountingEnumerable();
        var engine = new Engine(options => options.LimitStatements(100_000));
        engine.SetValue("items", items);
        engine.SetValue("hostFail", new Action(() => throw new InvalidOperationException("host failed")));

        var thrown = Caught.Exception(() => engine.Evaluate(YieldStarThrowHarness + "\n" + $$"""
            (async function () {
                const throws = {
                    statementLimit: function () { let n = 0; for (;;) { n++; } },
                    host: function () { hostFail(); },
                    doneStatementLimit: function () { return { get done() { let n = 0; for (;;) { n++; } } }; },
                    doneHost: function () { return { get done() { hostFail(); return true; } }; }
                };
                const delegate = operandFor('{{operand}}');
                if ('{{where}}' === 'own') { delegate.it.throw = throws.{{throwKind}}; }
                else { Object.getPrototypeOf([].values()).throw = throws.{{throwKind}}; }
                return String(await throwInto.{{kind}}(delegate.operand));
            })()
            """).UnwrapIfPromise());

        if (throwKind is "host" or "doneHost")
        {
            thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("host failed");
        }
        else
        {
            thrown.Should().BeOfType<Jint.Runtime.StatementsCountOverflowException>();
        }

        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// A step that throws marks the record done, so no IteratorClose follows it and no script <c>return</c> is called
    /// (https://tc39.es/ecma262/#sec-iteratorclose is reached only for the consumer's own abrupt completion): the CLR
    /// iterator disposes its enumerator through its native close and nothing else.
    /// </summary>
    [TestCase("moveNext")]
    [TestCase("current")]
    public void AStepThatThrowsCallsNoScriptReturn(string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.Execute("var calls = 0; Object.getPrototypeOf([].values()).return = function () { calls++; return {}; };");

        var thrown = Caught.Exception(() => engine.Evaluate("for (const x of items) { }"));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("step failed");
        engine.Evaluate("calls").AsNumber().Should().Be(0);
        items.Disposals.Should().Be(1);
    }

    private const string DictionaryHarness = """
        // The ways a loop over the wrapped dictionary `entries` can end, each answering how many entries it saw.
        const leave = {
            forOfToTheEnd: function () { let n = 0; for (const [k, v] of entries) { n++; } return String(n); },
            forOfBreak: function () { let n = 0; for (const [k, v] of entries) { n++; break; } return String(n); },
            forOfThrow: function () { let n = 0; try { for (const [k, v] of entries) { n++; throw 'E'; } } catch (e) { return n + ',caught:' + e; } },
            forOfReturn: function () { let n = 0; (function () { for (const [k, v] of entries) { n++; return; } })(); return String(n); },
            destructureFirst: function () { const [first] = entries; return String(first.length); },
            generatorReturn: function () {
                function* g() { for (const e of entries) { yield e; } }
                const it = g();
                it.next();
                return String(it.return('R').value);
            },
            forAwaitBreak: async function () { let n = 0; for await (const [k, v] of entries) { n++; break; } return String(n); },
            asyncGeneratorReturn: async function () {
                async function* g() { for await (const e of entries) { yield e; } }
                const it = g();
                await it.next();
                return String((await it.return('R')).value);
            }
        };
        """;

    /// <summary>
    /// A wrapped dictionary's iterator steps a key sequence that pulls from the host's key enumerator. Leaving the loop
    /// early has to dispose it, which reaches the host's: here a <c>yield</c> method's <c>finally</c> behind
    /// <c>SortedList.Keys</c>. Running to the end is the control — the key sequence ran off its end and disposed it.
    /// </summary>
    [TestCase("forOfToTheEnd", "2")]
    [TestCase("forOfBreak", "1")]
    [TestCase("forOfThrow", "1,caught:E")]
    [TestCase("forOfReturn", "1")]
    [TestCase("destructureFirst", "2")]
    [TestCase("generatorReturn", "R")]
    [TestCase("forAwaitBreak", "1")]
    [TestCase("asyncGeneratorReturn", "R")]
    public void LeavingALoopOverAWrappedDictionaryDisposesItsKeyEnumerator(string way, string expected)
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2 };
        var engine = new Engine();
        engine.SetValue("entries", entries);

        engine.Evaluate(DictionaryHarness + "\n" + $"leave.{way}()").UnwrapIfPromise().AsString().Should().Be(expected);
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    /// <summary>
    /// The same, for keys a host reports through <see cref="Options.InteropOptions.ObjectWrapperReportedPropertyKeys"/>:
    /// the dictionary's iterator steps that sequence, and leaving early has to dispose it too.
    /// </summary>
    [TestCase("forOfToTheEnd", "2")]
    [TestCase("forOfBreak", "1")]
    [TestCase("forOfThrow", "1,caught:E")]
    [TestCase("destructureFirst", "2")]
    [TestCase("forAwaitBreak", "1")]
    public void LeavingALoopOverAWrappedDictionaryDisposesTheReportedKeys(string way, string expected)
    {
        var finished = 0;

        IEnumerable<JsValue> ReportedKeys()
        {
            try
            {
                yield return "a";
                yield return "b";
            }
            finally
            {
                finished++;
            }
        }

        var engine = new Engine(options => options.Interop.ObjectWrapperReportedPropertyKeys =
            (_, target) => target is Dictionary<string, int> ? ReportedKeys() : null);
        engine.SetValue("entries", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });

        engine.Evaluate(DictionaryHarness + "\n" + $"leave.{way}()").UnwrapIfPromise().AsString().Should().Be(expected);
        finished.Should().Be(1);
    }

    private const string ThrowingStepHarness = """
        // Consumers of `items` whose second step throws a host exception, which reaches the host.
        const consume = {
            forOf: function () { const out = []; for (const x of items) { out.push(x); } return out.join(','); },
            spread: function () { return [...items].join(','); },
            destructure: function () { const [a, b, c] = items; return [a, b, c].join(','); },
            arrayFrom: function () { return Array.from(items).join(','); },
            forAwait: async function () { const out = []; for await (const x of items) { out.push(x); } return out.join(','); }
        };
        """;

    /// <summary>
    /// A step that throws — the host's <c>MoveNext</c>, or its <c>Current</c> — is an abrupt completion of
    /// <a href="https://tc39.es/ecma262/#sec-iteratorstepvalue">IteratorStepValue</a>, which marks the record done, so
    /// no IteratorClose follows it. The iterator has to dispose the host's enumerator itself, as a C# <c>foreach</c>
    /// does when <c>MoveNext</c> throws.
    /// </summary>
    [TestCase("forOf", "moveNext")]
    [TestCase("forOf", "current")]
    [TestCase("spread", "moveNext")]
    [TestCase("spread", "current")]
    [TestCase("destructure", "moveNext")]
    [TestCase("destructure", "current")]
    [TestCase("arrayFrom", "moveNext")]
    [TestCase("forAwait", "moveNext")]
    public void AStepThatThrowsDisposesTheEnumerator(string consumer, string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);

        var thrown = Caught.Exception(() => engine.Evaluate(ThrowingStepHarness + "\n" + $"consume.{consumer}()").UnwrapIfPromise());

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("step failed");
        items.Disposals.Should().Be(1);
    }

    private const string CatchHarness = """
        // Synchronous and asynchronous consumers of `items`. Each answers what the script caught.
        const attempt = async function (consumer) {
            try { await consumer(); return 'no throw'; }
            catch (e) { return e instanceof Error ? 'caught:' + e.constructor.name + ':' + e.message : 'caught:' + e; }
        };
        const consume = {
            forOf: () => { for (const x of items) { } },
            forOfBreak: () => { for (const x of items) { break; } },
            spread: () => [...items],
            spreadArguments: () => Math.max(...items),
            destructure: () => { const [a, b, c, d] = items; },
            destructureFirst: () => { const [a] = items; },
            arrayFrom: () => Array.from(items),
            setConstructor: () => new Set(items),
            yieldStar: () => { function* g() { yield* items; } for (const x of g()) { } },
            iteratorHelper: () => Iterator.from(items).toArray(),
            next: () => { const it = items[Symbol.iterator](); while (!it.next().done) { } },
            promiseAll: () => Promise.all(items),
            forAwait: async () => { for await (const x of items) { } },
            forAwaitBreak: async () => { for await (const x of items) { break; } },
            fromAsync: () => Array.fromAsync(items),
            asyncYieldStar: async () => { async function* g() { yield* items; } for await (const x of g()) { } }
        };
        """;

    private static readonly string[] _toTheEnd =
    [
        "forOf", "spread", "spreadArguments", "destructure", "arrayFrom", "setConstructor", "yieldStar", "iteratorHelper", "next", "promiseAll",
        "forAwait", "fromAsync", "asyncYieldStar",
    ];

    private static readonly string[] _leftEarly = ["forOfBreak", "destructureFirst", "forAwaitBreak"];

    private static IEnumerable<object[]> FaultsOfAnEnumerator()
        => _toTheEnd.SelectMany(static x => new object[][] { [x, "getEnumerator"], [x, "moveNext"], [x, "current"], [x, "dispose"] })
            .Concat(_leftEarly.Select(static x => new object[] { x, "dispose" }));

    /// <summary>
    /// With <c>CatchClrExceptions</c>, script catches what the host's enumerator throws in any of its members, in the
    /// synchronous consumers as in the asynchronous ones. The handler is asked once, and the enumerator is disposed once.
    /// </summary>
    [TestCaseSource(nameof(FaultsOfAnEnumerator))]
    public void ScriptCatchesAnExceptionOfTheEnumeratorThatTheHandlerTakes(string consumer, string fault)
    {
        var items = new FaultingEnumerable(fault);
        var asked = new List<Exception>();
        var engine = new Engine(options => options.Interop.ExceptionHandler = e => { asked.Add(e); return true; });
        engine.SetValue("items", items);

        engine.Evaluate(CatchHarness + "\n" + $"attempt(consume.{consumer})").UnwrapIfPromise().AsString()
            .Should().Be("caught:Error:" + Throw.GenericHostErrorMessage);

        asked.Should().ContainSingle().Which.Should().BeSameAs(items.Failure);
        items.Disposals.Should().Be(fault == "getEnumerator" ? 0 : 1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The exception reaches the host as it is when the handler leaves it to the host, after the one question, and when
    /// there is no handler.
    /// </summary>
    [TestCaseSource(nameof(FaultsOfAnEnumerator))]
    public void TheHostGetsAnExceptionOfTheEnumeratorThatTheHandlerRefuses(string consumer, string fault)
    {
        var items = new FaultingEnumerable(fault);
        var asked = 0;
        var engine = new Engine(options => options.Interop.ExceptionHandler = _ => { asked++; return false; });
        engine.SetValue("items", items);

        Caught.Exception(() => engine.Evaluate(CatchHarness + "\n" + $"attempt(consume.{consumer})").UnwrapIfPromise())
            .Should().BeSameAs(items.Failure);

        asked.Should().Be(1);
        items.Disposals.Should().Be(fault == "getEnumerator" ? 0 : 1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// What script throws inside a member of the enumerator is no exception of the host: script catches the same value, and
    /// the handler is not asked.
    /// </summary>
    [TestCase("forOf")]
    [TestCase("spread")]
    [TestCase("next")]
    [TestCase("forAwait")]
    [TestCase("fromAsync")]
    public void AnErrorOfTheScriptPassesTheEnumeratorAsItIs(string consumer)
    {
        static IEnumerable<int> Call(Action callback)
        {
            yield return 1;
            callback();
        }

        var asked = 0;
        var engine = new Engine(options => options.Interop.ExceptionHandler = _ => { asked++; return true; });
        engine.SetValue("call", new Func<Action, IEnumerable<int>>(Call));

        engine.Evaluate("const items = call(() => { throw 'E'; });\n" + CatchHarness + "\n" + $"attempt(consume.{consumer})")
            .UnwrapIfPromise().AsString().Should().Be("caught:E");
        asked.Should().Be(0);
    }

    /// <summary>A limit that script reaches inside a member of the enumerator ends the run, whatever the handler says.</summary>
    [TestCase("moveNext")]
    [TestCase("current")]
    [TestCase("dispose")]
    public void ALimitInsideTheEnumeratorEndsTheRun(string member)
    {
        var engine = new Engine(static options => options.CatchClrExceptions().LimitStatements(1_000));
        engine.Execute("function spin() { for (;;) { } }");
        var items = new FaultingEnumerable(member) { Fault = () => engine.Invoke("spin") };
        engine.SetValue("items", items);

        Caught.Exception(() => engine.Execute("try { for (const x of items) { } } catch { }"))
            .Should().BeOfType<StatementsCountOverflowException>();
        items.Disposals.Should().Be(1);
    }

    /// <summary>The same for the keys and the values of a wrapped dictionary.</summary>
    [TestCase("key", "forOf")]
    [TestCase("key", "next")]
    [TestCase("value", "forOf")]
    [TestCase("value", "next")]
    [TestCase("dispose", "forOfBreak")]
    public void ScriptCatchesAnExceptionOfAWrappedDictionary(string fault, string consumer)
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        entries.FailingKey = fault == "key" ? "b" : null;
        entries.FailingValueKey = fault == "value" ? "b" : null;
        entries.KeyDisposeThrows = fault == "dispose";
        var asked = 0;
        var engine = new Engine(options => options.Interop.ExceptionHandler = _ => { asked++; return true; });
        engine.SetValue("items", entries);

        engine.Evaluate(CatchHarness + "\n" + $"attempt(consume.{consumer})").UnwrapIfPromise().AsString()
            .Should().Be("caught:Error:" + Throw.GenericHostErrorMessage);

        asked.Should().Be(1);
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    /// <summary>
    /// After a step threw, the iterator is done: the next <c>next()</c> answers done without stepping the host's
    /// enumerator, which it has disposed, and a later close does not dispose it again.
    /// </summary>
    [TestCase("moveNext")]
    [TestCase("current")]
    public void ANextAfterAStepThatThrewAnswersDone(string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.Evaluate("globalThis.it = items[Symbol.iterator](); it.next().value").AsNumber().Should().Be(1);

        Caught.Exception(() => engine.Evaluate("it.next()")).Should().BeOfType<InvalidOperationException>();

        engine.Evaluate("const r = it.next(); r.done + ',' + r.value").AsString().Should().Be("true,undefined");
        engine.Evaluate("const [x] = it; String(x)").AsString().Should().Be("undefined");
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The same for a wrapped dictionary whose value read throws, which is the iterator's own step and not the key
    /// sequence's: the key sequence is still suspended inside its <c>foreach</c>, and the host's key enumerator with it.
    /// </summary>
    [TestCase("forOf")]
    [TestCase("spread")]
    [TestCase("destructure")]
    [TestCase("arrayFrom")]
    public void AStepWhoseValueReadThrowsDisposesTheDictionarysKeyEnumerator(string consumer)
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        entries.FailingValueKey = "b";
        var engine = new Engine();
        engine.SetValue("items", entries);

        var thrown = Caught.Exception(() => engine.Evaluate(ThrowingStepHarness + "\n" + $"consume.{consumer}()").UnwrapIfPromise());

        thrown.Should().NotBeNull();
        thrown!.ToString().Should().Contain("value failed");
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    /// <summary>
    /// After a dictionary's step threw, its iterator is done, and the entries after the failing one are not read.
    /// </summary>
    [Test]
    public void ANextAfterADictionaryStepThatThrewAnswersDone()
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        entries.FailingValueKey = "b";
        var engine = new Engine();
        engine.SetValue("items", entries);
        engine.Evaluate("globalThis.it = items[Symbol.iterator](); String(it.next().value)").AsString().Should().Be("a,1");

        Caught.Exception(() => engine.Evaluate("it.next()")).Should().NotBeNull();

        engine.Evaluate("const r = it.next(); r.done + ',' + r.value").AsString().Should().Be("true,undefined");
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    private const string DisposeThrowsHarness = """
        // Loops over `items` that end early, each answering what the script caught.
        const end = {
            forOfThrow: function () { try { for (const x of items) { throw 'E'; } } catch (e) { return 'caught:' + e; } },
            destructureThrow: function () {
                const target = { set x(v) { throw 'E'; } };
                try { [target.x] = items; } catch (e) { return 'caught:' + e; }
            },
            arrayFromMapperThrow: function () { try { Array.from(items, function () { throw 'E'; }); } catch (e) { return 'caught:' + e; } },
            forAwaitThrow: async function () { try { for await (const x of items) { throw 'E'; } } catch (e) { return 'caught:' + e; } },
            forOfBreak: function () { for (const x of items) { break; } return 'no throw'; }
        };
        """;

    /// <summary>
    /// <a href="https://tc39.es/ecma262/#sec-iteratorclose">IteratorClose</a> step 5: when the completion closing the
    /// iterator is a throw, it wins over whatever the close itself throws, so a host <c>Dispose</c> that throws does not
    /// replace the loop's own throw. Three rows are controls: a <c>for…of</c> and a <c>for await</c> left by a throw
    /// already discarded whatever their close threw, and a <c>break</c> closes with a normal completion, where the host's
    /// exception is the loop's result (step 6), as it is for a C# <c>foreach</c> left by a <c>break</c>.
    /// </summary>
    [TestCase("forOfThrow", "caught:E")]
    [TestCase("destructureThrow", "caught:E")]
    [TestCase("arrayFromMapperThrow", "caught:E")]
    [TestCase("forAwaitThrow", "caught:E")]
    [TestCase("forOfBreak", "dispose failed")]
    public void AHostDisposeThatThrowsDoesNotReplaceTheLoopsThrow(string way, string expected)
    {
        var items = new FaultingEnumerable("dispose");
        var engine = new Engine();
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, DisposeThrowsHarness + "\n" + $"end.{way}()").Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    /// <summary>The same for a wrapped dictionary whose host key enumerator throws as it is disposed.</summary>
    [TestCase("forOfThrow", "caught:E")]
    [TestCase("destructureThrow", "caught:E")]
    [TestCase("arrayFromMapperThrow", "caught:E")]
    [TestCase("forAwaitThrow", "caught:E")]
    [TestCase("forOfBreak", "dispose failed")]
    public void AHostKeyEnumeratorDisposeThatThrowsDoesNotReplaceTheLoopsThrow(string way, string expected)
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2 };
        entries.KeyDisposeThrows = true;
        var engine = new Engine();
        engine.SetValue("items", entries);

        AnswerOrHostFailure(engine, DisposeThrowsHarness + "\n" + $"end.{way}()").Should().Be(expected);
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    // What the script answered, or the message of the host exception that left Evaluate instead.
    private static string AnswerOrHostFailure(Engine engine, string script)
    {
        string? answer = null;
        var thrown = Caught.Exception(() => answer = engine.Evaluate(script).UnwrapIfPromise().AsString());
        if (thrown is null)
        {
            return answer!;
        }

        return thrown is InvalidOperationException ? thrown.Message : thrown.ToString();
    }

    /// <summary>
    /// A host collection of 1, 2 and 3 whose enumerator fails at one point: before there is one (<c>getEnumerator</c>), in
    /// its second <c>MoveNext</c> (<c>moveNext</c>), its second <c>Current</c> (<c>current</c>) or its <c>Dispose</c>
    /// (<c>dispose</c>). It counts its <c>Dispose</c> calls and the steps taken after one.
    /// </summary>
    private sealed class FaultingEnumerable(string fault) : IEnumerable<int>
    {
        public int Disposals;
        public int StepsAfterDisposal;

        public Exception Failure { get; } = new InvalidOperationException(fault == "dispose" ? "dispose failed" : "step failed");

        /// <summary>What happens at that point, in place of <see cref="Failure"/>.</summary>
        public Action? Fault { get; init; }

        public IEnumerator<int> GetEnumerator()
        {
            FailAt("getEnumerator");
            return new Enumerator(this);
        }

        private void FailAt(string member)
        {
            if (member == fault)
            {
                (Fault ?? (() => throw Failure))();
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(FaultingEnumerable owner) : IEnumerator<int>
        {
            private int _current;
            private bool _disposed;

            public int Current
            {
                get
                {
                    if (_current == 2)
                    {
                        owner.FailAt("current");
                    }

                    return _current;
                }
            }

            object IEnumerator.Current => Current;

            public bool MoveNext()
            {
                if (_disposed)
                {
                    owner.StepsAfterDisposal++;
                }

                if (_current >= 3)
                {
                    return false;
                }

                _current++;
                if (_current == 2)
                {
                    owner.FailAt("moveNext");
                }

                return true;
            }

            public void Reset() => _current = 0;

            public void Dispose()
            {
                _disposed = true;
                owner.Disposals++;
                owner.FailAt("dispose");
            }
        }
    }

    /// <summary>A host collection of 1, 2 and 3 whose enumerators count their <see cref="IDisposable.Dispose"/> calls.</summary>
    private sealed class CountingEnumerable : IEnumerable<int>
    {
        public int Disposals;
        public int StepsAfterDisposal;

        public IEnumerator<int> GetEnumerator() => new Enumerator(this);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(CountingEnumerable owner) : IEnumerator<int>
        {
            private int _current;
            private bool _disposed;

            public int Current => _current;

            object IEnumerator.Current => _current;

            public bool MoveNext()
            {
                if (_disposed)
                {
                    owner.StepsAfterDisposal++;
                }

                if (_current >= 3)
                {
                    return false;
                }

                _current++;
                return true;
            }

            public void Reset() => _current = 0;

            public void Dispose()
            {
                _disposed = true;
                owner.Disposals++;
            }
        }
    }

    /// <summary>
    /// A <see cref="SortedList"/> whose key enumerators are a <c>yield</c> method counting the times its <c>finally</c>
    /// ran. It can fail at <see cref="FailingKey"/>, reading <see cref="FailingValueKey"/>'s value, and throw from that
    /// <c>finally</c>.
    /// </summary>
    private sealed class KeyTrackingSortedList : SortedList
    {
        public int KeyEnumeratorsFinished;
        public string? FailingKey;
        public string? FailingValueKey;
        public bool KeyDisposeThrows;

        public override ICollection Keys => new TrackedKeys(this, base.Keys);

        public override object? this[object key]
        {
            get => FailingValueKey is not null && FailingValueKey.Equals(key) ? throw new InvalidOperationException("value failed") : base[key];
            set => base[key] = value;
        }

        private sealed class TrackedKeys(KeyTrackingSortedList owner, ICollection keys) : ICollection
        {
            public int Count => keys.Count;

            public bool IsSynchronized => false;

            public object SyncRoot => this;

            public void CopyTo(Array array, int index) => keys.CopyTo(array, index);

            public IEnumerator GetEnumerator()
            {
                try
                {
                    foreach (var key in keys)
                    {
                        yield return key.Equals(owner.FailingKey) ? throw new InvalidOperationException("key failed") : key;
                    }
                }
                finally
                {
                    owner.KeyEnumeratorsFinished++;
                    if (owner.KeyDisposeThrows)
                    {
                        throw new InvalidOperationException("dispose failed");
                    }
                }
            }
        }
    }
}
