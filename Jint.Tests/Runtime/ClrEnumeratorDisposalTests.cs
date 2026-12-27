#nullable enable

using System.Collections;
using Jint.Native;

namespace Jint.Tests.Runtime;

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
    [Theory]
    [InlineData("forOf", "1,2,3")]
    [InlineData("spread", "1,2,3")]
    [InlineData("arrayFrom", "1,2,3")]
    [InlineData("destructurePastTheEnd", "1,2,3,undefined")]
    [InlineData("restElement", "1|2,3")]
    [InlineData("setConstructor", "1,2,3")]
    [InlineData("generatorYieldStar", "1,2,3")]
    [InlineData("iteratorHelper", "10,20,30")]
    [InlineData("nextPastTheEnd", "1,2,3,done,done")]
    [InlineData("forAwait", "1,2,3")]
    [InlineData("asyncGeneratorForAwait", "1,2,3")]
    [InlineData("asyncGeneratorYieldStar", "1,2,3")]
    [InlineData("fromAsync", "1,2,3")]
    [InlineData("fromAsyncMapped", "10,20,30")]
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        // async iterator helpers that finish early over `it`: take at its limit and some.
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
            helperSomeStops: async function () { return String(await AsyncIterator.prototype.some.call(it, () => true)); }
        };
        """;

    /// <summary>
    /// A <c>return</c> the script gives a CLR collection's iterator, as its own property or on
    /// <c>%ArrayIteratorPrototype%</c>, is what <a href="https://tc39.es/ecma262/#sec-iteratorclose">IteratorClose</a>
    /// and <a href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</a> call, and the enumerator is
    /// still disposed, once, after it - whatever the <c>return</c> does, a throw and a non-object answer included
    /// (sebastienros/jint#4406). Jint used to dispose without reading <c>return</c> at all. An asynchronous close
    /// disposes once what the <c>return</c> answered has settled. <c>null</c> is no method, and the native close
    /// disposes in its place, as before. The outcomes are Node 26's for an array iterator given the same
    /// <c>return</c>: a loop left by <c>break</c> propagates what <c>return</c> throws, and a <c>TypeError</c> for a
    /// non-object answer, while a loop left by a throw keeps its own throw.
    /// </summary>
    [Theory]
    [InlineData("forOfBreak", "own", "ok", "done", 1)]
    [InlineData("forOfBreak", "own", "throws", "threw:R", 1)]
    [InlineData("forOfBreak", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("forOfBreak", "prototype", "ok", "done", 1)]
    [InlineData("forOfBreak", "null", "ok", "done", 0)]
    [InlineData("forOfThrow", "own", "ok", "caught:E", 1)]
    [InlineData("forOfThrow", "own", "throws", "caught:E", 1)]
    [InlineData("forOfThrow", "own", "nonObject", "caught:E", 1)]
    [InlineData("destructure", "own", "ok", "1", 1)]
    [InlineData("destructure", "own", "throws", "threw:R", 1)]
    [InlineData("destructure", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("yieldStarThrow", "own", "ok", "threw:TypeError", 1)]
    [InlineData("yieldStarThrow", "own", "throws", "threw:R", 1)]
    [InlineData("yieldStarThrow", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("yieldStarThrow", "null", "ok", "threw:TypeError", 0)]
    [InlineData("asyncIteratorBreak", "own", "ok", "done", 1)]
    [InlineData("asyncIteratorBreak", "own", "throws", "threw:R", 1)]
    [InlineData("asyncIteratorBreak", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("asyncIteratorBreak", "prototype", "ok", "done", 1)]
    [InlineData("asyncIteratorBreak", "null", "ok", "done", 0)]
    [InlineData("asyncIteratorThrow", "own", "ok", "caught:E", 1)]
    [InlineData("asyncIteratorThrow", "own", "throws", "caught:E", 1)]
    [InlineData("asyncIteratorThrow", "own", "nonObject", "caught:E", 1)]
    [InlineData("forAwaitBreak", "prototype", "ok", "done", 1)]
    [InlineData("forAwaitBreak", "prototype", "throws", "threw:R", 1)]
    [InlineData("forAwaitBreak", "prototype", "nonObject", "threw:TypeError", 1)]
    [InlineData("forAwaitBreak", "null", "ok", "done", 0)]
    [InlineData("fromAsyncMapperThrows", "prototype", "ok", "threw:M", 1)]
    [InlineData("fromAsyncMapperThrows", "null", "ok", "threw:M", 0)]
    [InlineData("asyncYieldStarThrow", "own", "ok", "threw:TypeError", 1)]
    [InlineData("asyncYieldStarThrow", "own", "throws", "threw:R", 1)]
    [InlineData("asyncYieldStarThrow", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("asyncYieldStarThrow", "prototype", "ok", "threw:TypeError", 1)]
    [InlineData("asyncYieldStarThrow", "null", "ok", "threw:TypeError", 0)]
    [InlineData("helperTakeAtLimit", "own", "ok", "done", 1)]
    [InlineData("helperTakeAtLimit", "own", "throws", "threw:R", 1)]
    [InlineData("helperTakeAtLimit", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("helperTakeAtLimit", "prototype", "ok", "done", 1)]
    [InlineData("helperTakeAtLimit", "null", "ok", "done", 0)]
    [InlineData("helperSomeStops", "own", "ok", "true", 1)]
    [InlineData("helperSomeStops", "own", "throws", "threw:R", 1)]
    [InlineData("helperSomeStops", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("helperSomeStops", "prototype", "ok", "true", 1)]
    [InlineData("helperSomeStops", "null", "ok", "true", 0)]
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
    /// the host's exception as the result, as the native close alone does. The async iterator helpers that finish early
    /// have their answer by then, and discard it.
    /// </summary>
    [Theory]
    [InlineData("forOfBreak", "ok", "dispose failed")]
    [InlineData("forOfBreak", "throws", "threw:R")]
    [InlineData("forOfBreak", "nonObject", "threw:TypeError")]
    [InlineData("forOfThrow", "throws", "caught:E")]
    [InlineData("destructure", "throws", "threw:R")]
    [InlineData("asyncIteratorBreak", "throws", "threw:R")]
    [InlineData("asyncIteratorBreak", "nonObject", "threw:TypeError")]
    [InlineData("asyncIteratorThrow", "ok", "caught:E")]
    [InlineData("asyncYieldStarThrow", "ok", "threw:TypeError")]
    [InlineData("asyncYieldStarThrow", "throws", "threw:R")]
    [InlineData("asyncYieldStarThrow", "nonObject", "threw:TypeError")]
    [InlineData("helperTakeAtLimit", "ok", "done")]
    [InlineData("helperTakeAtLimit", "missing", "done")]
    [InlineData("helperTakeAtLimit", "throws", "threw:R")]
    [InlineData("helperTakeAtLimit", "nonObject", "threw:TypeError")]
    [InlineData("helperSomeStops", "ok", "true")]
    [InlineData("helperSomeStops", "missing", "true")]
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
                    nonObject: function () { return 1; },
                    missing: null
                };
                globalThis.it = items[Symbol.iterator]();
                it.return = returns.{{kind}};
                try { return String(await leaveEarly.{{way}}()); }
                catch (e) { return 'threw:' + (typeof e === 'string' ? e : e.constructor.name); }
            })()
            """).Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// A host link on the iterator's chain whose own read of <c>return</c> throws: GetMethod's throw is IteratorClose's
    /// step 3, so a close under a throw completion keeps the loop's own throw (step 5), one under <c>break</c>
    /// propagates the host's, and the enumerator is disposed either way. The cached lookup never asks such a link
    /// itself, so the read happens inside the close, where both rules apply; asked first, its throw would have left
    /// before the close and skipped the release.
    /// </summary>
    [Theory]
    [InlineData("for (const x of items) { throw 'E'; }", "caught:E")]
    [InlineData("const target = { set x(v) { throw 'E'; } }; [target.x] = items;", "caught:E")]
    [InlineData("for (const x of items) { break; }", "caught:TypeError")]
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
    [Fact]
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
    [Theory]
    [InlineData("forAwaitBreak", "pending 0 done settled 1")]
    [InlineData("asyncYieldStarThrow", "pending 0 TypeError settled 1")]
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
    [Theory]
    [InlineData("sync", "items", "none", "ok", "R,true", 0)]
    [InlineData("sync", "items", "prototype", "ok", "r:R,true", 1)]
    [InlineData("sync", "items", "prototype", "throws", "threw:X", 1)]
    [InlineData("sync", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [InlineData("sync", "it", "none", "ok", "R,true", 0)]
    [InlineData("sync", "it", "own", "ok", "r:R,true", 1)]
    [InlineData("sync", "it", "own", "throws", "threw:X", 1)]
    [InlineData("sync", "it", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("async", "items", "none", "ok", "R,true", 0)]
    [InlineData("async", "items", "prototype", "ok", "r:R,true", 1)]
    [InlineData("async", "items", "prototype", "throws", "threw:X", 1)]
    [InlineData("async", "items", "prototype", "nonObject", "threw:TypeError", 1)]
    [InlineData("async", "it", "own", "ok", "r:R,true", 1)]
    [InlineData("async", "it", "own", "throws", "threw:X", 1)]
    [InlineData("async", "asyncIterable", "none", "ok", "R,true", 0)]
    [InlineData("async", "asyncIterable", "own", "ok", "r:R,true", 1)]
    [InlineData("async", "asyncIterable", "own", "throws", "threw:X", 1)]
    [InlineData("async", "asyncIterable", "own", "nonObject", "threw:TypeError", 1)]
    [InlineData("async", "asyncIterable", "prototype", "ok", "r:R,true", 1)]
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
    [Theory]
    [InlineData("sync", "items")]
    [InlineData("async", "items")]
    [InlineData("async", "asyncIterable")]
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
    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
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
    [Theory]
    [InlineData("sync", "items", "none", "ok", "dispose failed")]
    [InlineData("sync", "it", "own", "ok", "dispose failed")]
    [InlineData("sync", "it", "own", "throws", "threw:X")]
    [InlineData("sync", "it", "own", "nonObject", "threw:TypeError")]
    [InlineData("async", "items", "none", "ok", "dispose failed")]
    [InlineData("async", "asyncIterable", "none", "ok", "dispose failed")]
    [InlineData("async", "asyncIterable", "own", "ok", "dispose failed")]
    [InlineData("async", "asyncIterable", "own", "throws", "threw:X")]
    [InlineData("async", "asyncIterable", "own", "nonObject", "threw:TypeError")]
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
    [Theory]
    [InlineData("sync", "it", "own", "statementLimit")]
    [InlineData("sync", "it", "own", "host")]
    [InlineData("sync", "it", "own", "doneStatementLimit")]
    [InlineData("sync", "it", "own", "doneHost")]
    [InlineData("async", "asyncIterable", "own", "statementLimit")]
    [InlineData("async", "asyncIterable", "own", "host")]
    [InlineData("async", "asyncIterable", "own", "doneStatementLimit")]
    [InlineData("async", "asyncIterable", "own", "doneHost")]
    [InlineData("async", "items", "prototype", "statementLimit")]
    [InlineData("async", "items", "prototype", "host")]
    [InlineData("async", "items", "prototype", "doneStatementLimit")]
    [InlineData("async", "items", "prototype", "doneHost")]
    public void AReturnThatTripsAConstraintOrThrowsAHostExceptionStillDisposesTheEnumerator(
        string kind, string operand, string where, string returnKind)
    {
        var items = new CountingEnumerable();
        var engine = new Engine(options => options.MaxStatements(100_000));
        engine.SetValue("items", items);
        engine.SetValue("hostFail", new Action(() => throw new InvalidOperationException("host failed")));

        var thrown = Record.Exception(() => engine.Evaluate(YieldStarReturnHarness + "\n" + $$"""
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

    /// <summary>
    /// A step that throws marks the record done, so no IteratorClose follows it and no script <c>return</c> is called
    /// (https://tc39.es/ecma262/#sec-iteratorclose is reached only for the consumer's own abrupt completion): the CLR
    /// iterator disposes its enumerator through its native close and nothing else.
    /// </summary>
    [Theory]
    [InlineData("moveNext")]
    [InlineData("current")]
    public void AStepThatThrowsCallsNoScriptReturn(string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.Execute("var calls = 0; Object.getPrototypeOf([].values()).return = function () { calls++; return {}; };");

        var thrown = Record.Exception(() => engine.Evaluate("for (const x of items) { }"));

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
    [Theory]
    [InlineData("forOfToTheEnd", "2")]
    [InlineData("forOfBreak", "1")]
    [InlineData("forOfThrow", "1,caught:E")]
    [InlineData("forOfReturn", "1")]
    [InlineData("destructureFirst", "2")]
    [InlineData("generatorReturn", "R")]
    [InlineData("forAwaitBreak", "1")]
    [InlineData("asyncGeneratorReturn", "R")]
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
    [Theory]
    [InlineData("forOfToTheEnd", "2")]
    [InlineData("forOfBreak", "1")]
    [InlineData("forOfThrow", "1,caught:E")]
    [InlineData("destructureFirst", "2")]
    [InlineData("forAwaitBreak", "1")]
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
    [Theory]
    [InlineData("forOf", "moveNext")]
    [InlineData("forOf", "current")]
    [InlineData("spread", "moveNext")]
    [InlineData("spread", "current")]
    [InlineData("destructure", "moveNext")]
    [InlineData("destructure", "current")]
    [InlineData("arrayFrom", "moveNext")]
    [InlineData("forAwait", "moveNext")]
    public void AStepThatThrowsDisposesTheEnumerator(string consumer, string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);

        var thrown = Record.Exception(() => engine.Evaluate(ThrowingStepHarness + "\n" + $"consume.{consumer}()").UnwrapIfPromise());

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("step failed");
        items.Disposals.Should().Be(1);
    }

    /// <summary>
    /// After a step threw, the iterator is done: the next <c>next()</c> answers done without stepping the host's
    /// enumerator, which it has disposed, and a later close does not dispose it again.
    /// </summary>
    [Theory]
    [InlineData("moveNext")]
    [InlineData("current")]
    public void ANextAfterAStepThatThrewAnswersDone(string fault)
    {
        var items = new FaultingEnumerable(fault);
        var engine = new Engine();
        engine.SetValue("items", items);
        engine.Evaluate("globalThis.it = items[Symbol.iterator](); it.next().value").AsNumber().Should().Be(1);

        Record.Exception(() => engine.Evaluate("it.next()")).Should().BeOfType<InvalidOperationException>();

        engine.Evaluate("const r = it.next(); r.done + ',' + r.value").AsString().Should().Be("true,undefined");
        engine.Evaluate("const [x] = it; String(x)").AsString().Should().Be("undefined");
        items.Disposals.Should().Be(1);
        items.StepsAfterDisposal.Should().Be(0);
    }

    /// <summary>
    /// The same for a wrapped dictionary whose value read throws, which is the iterator's own step and not the key
    /// sequence's: the key sequence is still suspended inside its <c>foreach</c>, and the host's key enumerator with it.
    /// </summary>
    [Theory]
    [InlineData("forOf")]
    [InlineData("spread")]
    [InlineData("destructure")]
    [InlineData("arrayFrom")]
    public void AStepWhoseValueReadThrowsDisposesTheDictionarysKeyEnumerator(string consumer)
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        entries.FailingValueKey = "b";
        var engine = new Engine();
        engine.SetValue("items", entries);

        var thrown = Record.Exception(() => engine.Evaluate(ThrowingStepHarness + "\n" + $"consume.{consumer}()").UnwrapIfPromise());

        thrown.Should().NotBeNull();
        thrown!.ToString().Should().Contain("value failed");
        entries.KeyEnumeratorsFinished.Should().Be(1);
    }

    /// <summary>
    /// After a dictionary's step threw, its iterator is done, and the entries after the failing one are not read.
    /// </summary>
    [Fact]
    public void ANextAfterADictionaryStepThatThrewAnswersDone()
    {
        var entries = new KeyTrackingSortedList { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        entries.FailingValueKey = "b";
        var engine = new Engine();
        engine.SetValue("items", entries);
        engine.Evaluate("globalThis.it = items[Symbol.iterator](); String(it.next().value)").AsString().Should().Be("a,1");

        Record.Exception(() => engine.Evaluate("it.next()")).Should().NotBeNull();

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
    [Theory]
    [InlineData("forOfThrow", "caught:E")]
    [InlineData("destructureThrow", "caught:E")]
    [InlineData("arrayFromMapperThrow", "caught:E")]
    [InlineData("forAwaitThrow", "caught:E")]
    [InlineData("forOfBreak", "dispose failed")]
    public void AHostDisposeThatThrowsDoesNotReplaceTheLoopsThrow(string way, string expected)
    {
        var items = new FaultingEnumerable("dispose");
        var engine = new Engine();
        engine.SetValue("items", items);

        AnswerOrHostFailure(engine, DisposeThrowsHarness + "\n" + $"end.{way}()").Should().Be(expected);
        items.Disposals.Should().Be(1);
    }

    /// <summary>The same for a wrapped dictionary whose host key enumerator throws as it is disposed.</summary>
    [Theory]
    [InlineData("forOfThrow", "caught:E")]
    [InlineData("destructureThrow", "caught:E")]
    [InlineData("arrayFromMapperThrow", "caught:E")]
    [InlineData("forAwaitThrow", "caught:E")]
    [InlineData("forOfBreak", "dispose failed")]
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
        var thrown = Record.Exception(() => answer = engine.Evaluate(script).UnwrapIfPromise().AsString());
        if (thrown is null)
        {
            return answer!;
        }

        return thrown is InvalidOperationException ? thrown.Message : thrown.ToString();
    }

    /// <summary>
    /// A host collection of 1, 2 and 3 whose enumerator fails at one point: its second <c>MoveNext</c>
    /// (<c>moveNext</c>), its second <c>Current</c> (<c>current</c>) or its <c>Dispose</c> (<c>dispose</c>). It counts
    /// its <c>Dispose</c> calls and the steps taken after one.
    /// </summary>
    private sealed class FaultingEnumerable(string fault) : IEnumerable<int>
    {
        public int Disposals;
        public int StepsAfterDisposal;

        public IEnumerator<int> GetEnumerator() => new Enumerator(this, fault);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(FaultingEnumerable owner, string fault) : IEnumerator<int>
        {
            private int _current;
            private bool _disposed;

            public int Current => fault == "current" && _current == 2 ? throw new InvalidOperationException("step failed") : _current;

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
                return fault == "moveNext" && _current == 2 ? throw new InvalidOperationException("step failed") : true;
            }

            public void Reset() => _current = 0;

            public void Dispose()
            {
                _disposed = true;
                owner.Disposals++;
                if (fault == "dispose")
                {
                    throw new InvalidOperationException("dispose failed");
                }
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
    /// ran. It can fail reading <see cref="FailingValueKey"/>'s value, and throw from that <c>finally</c>.
    /// </summary>
    private sealed class KeyTrackingSortedList : SortedList
    {
        public int KeyEnumeratorsFinished;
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
                        yield return key;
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
