#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins how an async iterator helper that finishes early closes its source: through
/// <a href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</a>, which awaits what <c>return</c>
/// answered (step 4.d) and then decides what the close raises (steps 5 to 8). <c>take</c> at its limit, and
/// <c>some</c>, <c>every</c> and <c>find</c> stopping early, close with a normal completion
/// (<a href="https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.take">take</a>,
/// <a href="https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.some">some</a>), so a
/// <c>return</c> that throws, rejects or answers something other than an object fails them.
/// <para>
/// Jint called <c>return</c> synchronously inside a <c>try</c> that swallowed everything and settled at once
/// (sebastienros/jint#4500). Expected values are Node 26's: with the core-js 3.51 polyfill for the helpers, since Node
/// has no <c>AsyncIterator</c>, and natively for the control that runs beside them, a <c>for await</c> leaving its loop.
/// The closes under a throw completion, and a helper's own <c>return()</c>, are not awaited like this on 4.x.
/// </para>
/// </summary>
public class AsyncIteratorHelperCloseTests
{
    private const string Harness = """
        // A TypeError is the engine's, whose message differs between engines; every other error is the script's own.
        function describe(e) { return e instanceof TypeError ? 'TypeError' : e instanceof Error ? e.name + ':' + e.message : 'value:' + String(e); }
        function settle(p, log) {
            return p.then(
                v => 'fulfilled:' + JSON.stringify(v) + '|' + log.join(','),
                e => 'rejected:' + describe(e) + '|' + log.join(','));
        }

        // A `return` that answers `how`, logging `return` when called and `then` when a thenable it answered is awaited.
        // `missing` is no return at all; `getterThrows` is a return getter that throws.
        function attachReturn(target, how, log) {
            const thenable = (ok) => ({ then(f, r) { log.push('then'); ok ? f({}) : r(new RangeError('r')); } });
            let fn;
            switch (how) {
                case 'missing': return target;
                case 'getterThrows':
                    Object.defineProperty(target, 'return', { get() { log.push('get'); throw new RangeError('g'); } });
                    return target;
                case 'throws': fn = () => { throw new RangeError('r'); }; break;
                case 'rejects': fn = () => Promise.reject(new RangeError('r')); break;
                case 'number': fn = () => 5; break;
                case 'promiseOfNumber': fn = () => Promise.resolve(5); break;
                case 'undefined': fn = () => undefined; break;
                case 'object': fn = () => ({}); break;
                case 'promiseOfObject': fn = () => Promise.resolve({}); break;
                case 'thenable': fn = () => thenable(true); break;
                case 'thenableRejects': fn = () => thenable(false); break;
            }
            target.return = function () { log.push('return:' + arguments.length + ':' + (this === target)); return fn(); };
            return target;
        }

        function asyncSource(how, log) {
            return attachReturn({ next() { log.push('next'); return Promise.resolve({ value: 1, done: false }); } }, how, log);
        }

        // take at its limit, and some/every/find finishing early: ? AsyncIteratorClose(iterated, NormalCompletion(...)).
        function finish(name, how) {
            const log = [];
            const src = asyncSource(how, log);
            const P = AsyncIterator.prototype;
            switch (name) {
                case 'take': return settle(P.take.call(src, 0).next(), log);
                case 'takeAfterOne': { const h = P.take.call(src, 1); return settle(h.next().then(() => h.next()), log); }
                case 'some': return settle(P.some.call(src, () => true), log);
                case 'every': return settle(P.every.call(src, () => false), log);
                case 'find': return settle(P.find.call(src, () => true), log);
                case 'forAwait': return settle((async () => { for await (const x of { [Symbol.asyncIterator]() { return src; } }) { return true; } })(), log);
            }
        }

        // The microtask order: a tick ladder starts inside `return`, so where the helper settles among the ladder's ticks is how
        // many jobs the close took after `return` was called.
        function order(name, how) {
            const log = [];
            let ticks = 0;
            let done;
            const finished = new Promise(r => { done = r; });
            const tick = () => { log.push('t' + ticks++); if (ticks < 8) Promise.resolve().then(tick); else done(log.join(',')); };
            const src = attachReturn({ next() { return Promise.resolve({ value: 1, done: false }); } }, how, log);
            const original = src.return;
            src.return = function () { Promise.resolve().then(tick); return original.call(this); };
            const P = AsyncIterator.prototype;
            let p;
            switch (name) {
                case 'take': p = P.take.call(src, 0).next(); break;
                case 'some': p = P.some.call(src, () => true); break;
                case 'every': p = P.every.call(src, () => false); break;
                case 'find': p = P.find.call(src, () => true); break;
                case 'forAwait': p = (async () => { for await (const x of { [Symbol.asyncIterator]() { return src; } }) { return true; } })(); break;
            }
            p.then(() => log.push('fulfilled'), e => log.push('rejected:' + describe(e)));
            return finished;
        }
        """;

    private static string Run(string script) =>
        new Engine().Evaluate(Harness + "\n" + script).UnwrapIfPromise().AsString();

    /// <summary>
    /// <c>? AsyncIteratorClose(iterated, NormalCompletion(…))</c>: what <c>return</c> throws, a rejection and an answer
    /// that is not an object (a <c>TypeError</c>, after the Await) each fail the helper; an object answer, a thenable
    /// that fulfils with one, and a missing <c>return</c> let it finish. <c>return</c> is called once, with no
    /// arguments and the source as <c>this</c>, and a thenable it answered is awaited. A <c>for await</c> whose body
    /// returns is the native control.
    /// </summary>
    [Theory]
    [InlineData("take", "throws", "rejected:RangeError:r|return:0:true")]
    [InlineData("take", "rejects", "rejected:RangeError:r|return:0:true")]
    [InlineData("take", "number", "rejected:TypeError|return:0:true")]
    [InlineData("take", "promiseOfNumber", "rejected:TypeError|return:0:true")]
    [InlineData("take", "undefined", "rejected:TypeError|return:0:true")]
    [InlineData("take", "object", "fulfilled:{\"done\":true}|return:0:true")]
    [InlineData("take", "promiseOfObject", "fulfilled:{\"done\":true}|return:0:true")]
    [InlineData("take", "thenable", "fulfilled:{\"done\":true}|return:0:true,then")]
    [InlineData("take", "thenableRejects", "rejected:RangeError:r|return:0:true,then")]
    [InlineData("take", "missing", "fulfilled:{\"done\":true}|")]
    [InlineData("take", "getterThrows", "rejected:RangeError:g|get")]
    [InlineData("takeAfterOne", "throws", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("takeAfterOne", "rejects", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("takeAfterOne", "number", "rejected:TypeError|next,return:0:true")]
    [InlineData("takeAfterOne", "promiseOfNumber", "rejected:TypeError|next,return:0:true")]
    [InlineData("takeAfterOne", "undefined", "rejected:TypeError|next,return:0:true")]
    [InlineData("takeAfterOne", "object", "fulfilled:{\"done\":true}|next,return:0:true")]
    [InlineData("takeAfterOne", "promiseOfObject", "fulfilled:{\"done\":true}|next,return:0:true")]
    [InlineData("takeAfterOne", "thenable", "fulfilled:{\"done\":true}|next,return:0:true,then")]
    [InlineData("takeAfterOne", "thenableRejects", "rejected:RangeError:r|next,return:0:true,then")]
    [InlineData("takeAfterOne", "missing", "fulfilled:{\"done\":true}|next")]
    [InlineData("takeAfterOne", "getterThrows", "rejected:RangeError:g|next,get")]
    [InlineData("some", "throws", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("some", "rejects", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("some", "number", "rejected:TypeError|next,return:0:true")]
    [InlineData("some", "promiseOfNumber", "rejected:TypeError|next,return:0:true")]
    [InlineData("some", "undefined", "rejected:TypeError|next,return:0:true")]
    [InlineData("some", "object", "fulfilled:true|next,return:0:true")]
    [InlineData("some", "promiseOfObject", "fulfilled:true|next,return:0:true")]
    [InlineData("some", "thenable", "fulfilled:true|next,return:0:true,then")]
    [InlineData("some", "thenableRejects", "rejected:RangeError:r|next,return:0:true,then")]
    [InlineData("some", "missing", "fulfilled:true|next")]
    [InlineData("some", "getterThrows", "rejected:RangeError:g|next,get")]
    [InlineData("every", "throws", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("every", "rejects", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("every", "number", "rejected:TypeError|next,return:0:true")]
    [InlineData("every", "promiseOfNumber", "rejected:TypeError|next,return:0:true")]
    [InlineData("every", "undefined", "rejected:TypeError|next,return:0:true")]
    [InlineData("every", "object", "fulfilled:false|next,return:0:true")]
    [InlineData("every", "promiseOfObject", "fulfilled:false|next,return:0:true")]
    [InlineData("every", "thenable", "fulfilled:false|next,return:0:true,then")]
    [InlineData("every", "thenableRejects", "rejected:RangeError:r|next,return:0:true,then")]
    [InlineData("every", "missing", "fulfilled:false|next")]
    [InlineData("every", "getterThrows", "rejected:RangeError:g|next,get")]
    [InlineData("find", "throws", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("find", "rejects", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("find", "number", "rejected:TypeError|next,return:0:true")]
    [InlineData("find", "promiseOfNumber", "rejected:TypeError|next,return:0:true")]
    [InlineData("find", "undefined", "rejected:TypeError|next,return:0:true")]
    [InlineData("find", "object", "fulfilled:1|next,return:0:true")]
    [InlineData("find", "promiseOfObject", "fulfilled:1|next,return:0:true")]
    [InlineData("find", "thenable", "fulfilled:1|next,return:0:true,then")]
    [InlineData("find", "thenableRejects", "rejected:RangeError:r|next,return:0:true,then")]
    [InlineData("find", "missing", "fulfilled:1|next")]
    [InlineData("find", "getterThrows", "rejected:RangeError:g|next,get")]
    [InlineData("forAwait", "throws", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("forAwait", "rejects", "rejected:RangeError:r|next,return:0:true")]
    [InlineData("forAwait", "number", "rejected:TypeError|next,return:0:true")]
    [InlineData("forAwait", "promiseOfNumber", "rejected:TypeError|next,return:0:true")]
    [InlineData("forAwait", "undefined", "rejected:TypeError|next,return:0:true")]
    [InlineData("forAwait", "object", "fulfilled:true|next,return:0:true")]
    [InlineData("forAwait", "promiseOfObject", "fulfilled:true|next,return:0:true")]
    [InlineData("forAwait", "thenable", "fulfilled:true|next,return:0:true,then")]
    [InlineData("forAwait", "thenableRejects", "rejected:RangeError:r|next,return:0:true,then")]
    [InlineData("forAwait", "missing", "fulfilled:true|next")]
    [InlineData("forAwait", "getterThrows", "rejected:RangeError:g|next,get")]
    public void ANormalCompletionCloseAwaitsReturnAndRaisesWhatItDecides(string name, string how, string expected)
    {
        Run($"finish('{name}', '{how}')").Should().Be(expected);
    }

    /// <summary>
    /// The microtask order. A tick ladder starts inside <c>return</c>, so where the helper settles among its ticks is
    /// how many jobs the close took: one Await of what <c>return</c> answered (two jobs for a thenable, the second after
    /// its <c>then</c> ran), and then the settlement, as a <c>for await</c> leaving its loop does it.
    /// </summary>
    [Theory]
    [InlineData("take", "promiseOfObject", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("take", "object", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("take", "thenable", "return:0:true,t0,then,t1,t2,fulfilled,t3,t4,t5,t6,t7")]
    [InlineData("take", "rejects", "return:0:true,t0,t1,rejected:RangeError:r,t2,t3,t4,t5,t6,t7")]
    [InlineData("take", "promiseOfNumber", "return:0:true,t0,t1,rejected:TypeError,t2,t3,t4,t5,t6,t7")]
    [InlineData("some", "promiseOfObject", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("some", "object", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("some", "thenable", "return:0:true,t0,then,t1,t2,fulfilled,t3,t4,t5,t6,t7")]
    [InlineData("some", "rejects", "return:0:true,t0,t1,rejected:RangeError:r,t2,t3,t4,t5,t6,t7")]
    [InlineData("some", "promiseOfNumber", "return:0:true,t0,t1,rejected:TypeError,t2,t3,t4,t5,t6,t7")]
    [InlineData("every", "promiseOfObject", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("every", "object", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("every", "thenable", "return:0:true,t0,then,t1,t2,fulfilled,t3,t4,t5,t6,t7")]
    [InlineData("every", "rejects", "return:0:true,t0,t1,rejected:RangeError:r,t2,t3,t4,t5,t6,t7")]
    [InlineData("every", "promiseOfNumber", "return:0:true,t0,t1,rejected:TypeError,t2,t3,t4,t5,t6,t7")]
    [InlineData("find", "promiseOfObject", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("find", "object", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("find", "thenable", "return:0:true,t0,then,t1,t2,fulfilled,t3,t4,t5,t6,t7")]
    [InlineData("find", "rejects", "return:0:true,t0,t1,rejected:RangeError:r,t2,t3,t4,t5,t6,t7")]
    [InlineData("find", "promiseOfNumber", "return:0:true,t0,t1,rejected:TypeError,t2,t3,t4,t5,t6,t7")]
    [InlineData("forAwait", "promiseOfObject", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("forAwait", "object", "return:0:true,t0,t1,fulfilled,t2,t3,t4,t5,t6,t7")]
    [InlineData("forAwait", "thenable", "return:0:true,t0,then,t1,t2,fulfilled,t3,t4,t5,t6,t7")]
    [InlineData("forAwait", "rejects", "return:0:true,t0,t1,rejected:RangeError:r,t2,t3,t4,t5,t6,t7")]
    [InlineData("forAwait", "promiseOfNumber", "return:0:true,t0,t1,rejected:TypeError,t2,t3,t4,t5,t6,t7")]
    public void TheCloseSettlesAfterTheAwaitOfWhatReturnAnswered(string name, string how, string expected)
    {
        Run($"order('{name}', '{how}')").Should().Be(expected);
    }

    /// <summary>
    /// The <c>TypeError</c> for an answer that is not an object is one of the realm the helper belongs to. It is raised in
    /// a promise job, where no script is on the stack to name that realm.
    /// </summary>
    [Theory]
    [InlineData("take.call(source, 0).next()")]
    [InlineData("some.call(source, () => true)")]
    [InlineData("every.call(source, () => false)")]
    [InlineData("find.call(source, () => true)")]
    public void TheTypeErrorBelongsToTheRealmOfTheHelper(string call)
    {
        var engine = new Engine();

        engine.Execute("var shadow = new ShadowRealm();");
        engine.Evaluate($$"""
            shadow.evaluate(`
                var outcome = 'pending';
                var source = { next: () => ({ value: 1 }), return: () => Promise.resolve(5) };
                AsyncIterator.prototype.{{call}}.catch(e => { outcome = e.constructor === TypeError && e instanceof TypeError; });
                0`)
            """);

        engine.Evaluate("shadow.evaluate('outcome')").Should().Be(JsBoolean.True);
    }
}
