#nullable enable

using AwesomeAssertions.Execution;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Tests.Runtime;

/// <summary>
/// Every place the language awaits a value, timed against the microtask queue, with four kinds of promise awaited.
/// <see href="https://tc39.es/ecma262/#await">Await</see> starts with <c>? PromiseResolve(%Promise%, value)</c>, and
/// <see href="https://tc39.es/ecma262/#sec-promise-resolve">PromiseResolve</see> reads a promise's <c>constructor</c>:
/// a promise whose <c>constructor</c> is <c>%Promise%</c> is awaited as it is, one whose <c>constructor</c> is anything
/// else is wrapped in a new <c>%Promise%</c>, which reaches it through its <c>then</c> two microtasks later, and a
/// getter that throws makes the await itself a throw completion, before anything suspends.
/// <para>
/// Jint skipped that read for a native promise in an <c>await</c> expression, an async function's <c>await using</c>
/// disposal and several other places (sebastienros/jint#4361): a throwing getter was never called and the promise
/// resolved the await, and a promise subclass was awaited as if it were a <c>%Promise%</c>.
/// </para>
/// <para>
/// The kinds: <c>poisoned</c> is a native promise whose own <c>constructor</c> getter logs and throws <c>C</c>,
/// <c>observed</c> one whose getter logs and answers <c>Promise</c>, <c>subclassed</c> an instance of a
/// <c>Promise</c> subclass whose <c>then</c> logs, and <c>native</c> an untouched promise, the lane that must stay
/// as fast as it was. Each log is the body's own entries interleaved with a ladder of microtasks <c>t1</c>,
/// <c>t2</c>, … started just before the request; <c>called</c> is the statement after it. Every expected log is
/// Node 24's, bar one: Node reads the <c>constructor</c> of an <c>await using</c> dispose result twice, where
/// <see href="https://tc39.es/ecma262/#sec-disposeresources">DisposeResources</see> awaits it once
/// (<c>Await(result.[[Value]])</c>), so it is read once.
/// </para>
/// </summary>
public class AwaitPromiseResolveTests
{
    private const string Prelude = """
        function ladder(log, n) {
          let p = Promise.resolve();
          for (let i = 1; i <= n; i++) {
            const k = i;
            p = p.then(() => { log.push('t' + k); });
          }
          return p;
        }
        function show(v) { return v !== null && typeof v === 'object' ? JSON.stringify(v) : String(v); }
        function fmt(r) {
          return r !== null && typeof r === 'object' && 'done' in r ? '{' + show(r.value) + ',' + r.done + '}' : show(r);
        }
        function poisoned(log, value) {
          const p = Promise.resolve(value);
          Object.defineProperty(p, 'constructor', { get() { log.push('get constructor'); throw 'C'; } });
          return p;
        }
        function observed(log, value) {
          const p = Promise.resolve(value);
          Object.defineProperty(p, 'constructor', { get() { log.push('get constructor'); return Promise; } });
          return p;
        }
        function subclassed(log, value) {
          class Sub extends Promise {
            then(f, r) { log.push('then'); return super.then(f, r); }
          }
          return Sub.resolve(value);
        }
        function native(log, value) { return Promise.resolve(value); }
        // make builds the function or the generator, started says whether a generator is first run to its first
        // yield, and request makes the request whose answer is logged. The ladder is started just before it.
        async function probe(make, request, started) {
          const log = [];
          const it = make(log);
          if (started) {
            await it.next();
          }
          const done = ladder(log, 9);
          request(it, log).then(r => log.push('resolved ' + fmt(r)), e => log.push('rejected ' + show(e)));
          log.push('called');
          return done.then(() => log.join(', '));
        }

        """;

    /// <summary>
    /// The await sites an async function and an async generator share, each with the kind of promise standing in as
    /// <c>MAKE</c>.
    /// </summary>
    private static readonly Dictionary<string, string> SitesInBothKinds = new()
    {
        ["AnAwaitExpression"] =
            "try { log.push('got ' + await MAKE(log, 1)); } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // AsyncIteratorClose awaits what the iterator's return() answers (step 5.c).
        ["AnAwaitInAForAwaitIteratorClose"] =
            "const src = { [Symbol.asyncIterator]() { return { next() { return { value: 1, done: false }; }, return() { log.push('return'); return MAKE(log, {}); } }; } }; try { for await (const x of src) { log.push('body ' + x); break; } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // ... and does so for a loop left by a throw as well, which step 5 then hands on whatever the await settled with
        // (sebastienros/jint#4354).
        ["AnAwaitInAForAwaitIteratorCloseOnAThrow"] =
            "const src = { [Symbol.asyncIterator]() { return { next() { return { value: 1, done: false }; }, return() { log.push('return'); return MAKE(log, {}); } }; } }; try { for await (const x of src) { log.push('body ' + x); throw 'E'; } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        ["AnAwaitOfAForAwaitNextResult"] =
            "const src = { [Symbol.asyncIterator]() { let i = 0; return { next() { return MAKE(log, { value: i, done: i++ > 0 }); } }; } }; try { for await (const x of src) { log.push('body ' + x); } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // DisposeResources awaits an async dispose method's result (step 4.e.ii.1) as a block ends ...
        ["ABlocksAwaitUsing"] =
            "try { { await using r = { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }; log.push('body'); } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // ... as the body ends ...
        ["TheBodysAwaitUsing"] =
            "await using r = { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }; log.push('body');",
        // ... and as an iteration of a for-of or a for-await-of ends.
        ["AForOfAwaitUsing"] =
            "try { for (await using r of [{ [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }]) { log.push('body'); } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // ... and as a for loop with an `await using` header ends.
        ["AForAwaitUsingHeader"] =
            "try { for (await using r = { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }; ;) { log.push('body'); break; } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
        // An iterator with no return(), so that the log is the disposal's alone: the close the throw completion takes
        // would otherwise await what return() answers, which AnAwaitInAForAwaitIteratorCloseOnAThrow is about.
        ["AForAwaitOfAwaitUsing"] =
            "const src = { [Symbol.asyncIterator]() { let i = 0; return { next() { return { value: { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }, done: i++ > 0 }; } }; } }; try { for await (await using r of src) { log.push('body'); } } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
    };

    /// <summary>
    /// The await sites only an async generator has: its body, the request that reaches it, and whether the generator
    /// is first run to its first yield.
    /// </summary>
    private static readonly Dictionary<string, (string Body, string Request, bool Started)> SitesInAnAsyncGenerator = new()
    {
        // yield* awaits each answer of its delegate, whatever the request
        // (https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation, step 7).
        ["AYieldStarNextResult"] = (
            "const inner = { [Symbol.asyncIterator]() { return { next() { log.push('next'); return MAKE(log, { value: 'v', done: true }); } }; } }; try { log.push('got ' + (yield* inner)); } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.next()", false),
        ["AYieldStarNextResultThatYields"] = (
            "const inner = { [Symbol.asyncIterator]() { return { next() { log.push('next'); return MAKE(log, { value: 'v', done: false }); } }; } }; try { yield* inner; } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.next()", false),
        ["AYieldStarReturnResult"] = (
            "const inner = { [Symbol.asyncIterator]() { return { next() { return { value: 1, done: false }; }, return(v) { log.push('return ' + v); return MAKE(log, { value: v, done: true }); } }; } }; try { yield* inner; } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.return(5)", true),
        ["AYieldStarThrowResult"] = (
            "const inner = { [Symbol.asyncIterator]() { return { next() { return { value: 1, done: false }; }, throw(e) { log.push('throw ' + e); return MAKE(log, { value: 'x', done: true }); } }; } }; try { log.push('got ' + (yield* inner)); } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.throw('E')", true),
        // https://tc39.es/ecma262/#sec-asyncgeneratoryield awaits the operand.
        ["AYield"] = (
            "try { yield MAKE(log, 1); } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.next()", false),
        ["AReturnStatement"] = (
            "try { return MAKE(log, 1); } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.next()", false),
        ["AReturnResumptionAtAYield"] = (
            "try { yield 1; } catch (e) { log.push('caught ' + show(e)); } log.push('after');",
            "it.return(MAKE(log, 5))", true),
        ["AReturnBeforeTheStart"] = (
            "yield 1;",
            "it.return(MAKE(log, 5))", false),
    };

    /// <summary>
    /// A site and a kind of promise, then the log as an async function and as an async generator.
    /// </summary>
    public static TheoryData<string, string, string> InBothKinds => new()
    {
        // The specification's answer: Node 24 crashes on a for loop with an `await using` header. The loop disposes its
        // header as a block disposes its declarations, so the log is ABlocksAwaitUsing/poisoned's, which is Node's.
        { "AForAwaitUsingHeader/poisoned", "body, dispose, get constructor, caught C, after, called, t1, resolved undefined, t2, t3, t4, t5, t6, t7, t8, t9", "body, dispose, get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitExpression/poisoned", "get constructor, caught C, after, called, t1, resolved undefined, t2, t3, t4, t5, t6, t7, t8, t9", "get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitExpression/observed", "get constructor, called, t1, got 1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "get constructor, called, t1, got 1, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitExpression/subclassed", "called, t1, then, t2, t3, got 1, after, t4, resolved undefined, t5, t6, t7, t8, t9", "called, t1, then, t2, t3, got 1, after, t4, resolved {undefined,true}, t5, t6, t7, t8, t9" },
        { "AnAwaitExpression/native", "called, t1, got 1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "called, t1, got 1, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorClose/poisoned", "called, t1, body 1, return, get constructor, caught C, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, get constructor, caught C, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorClose/observed", "called, t1, body 1, return, get constructor, t2, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, get constructor, t2, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorClose/subclassed", "called, t1, body 1, return, t2, then, t3, t4, after, t5, resolved undefined, t6, t7, t8, t9", "called, t1, body 1, return, t2, then, t3, t4, after, t5, resolved {undefined,true}, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorClose/native", "called, t1, body 1, return, t2, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, t2, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorCloseOnAThrow/poisoned", "called, t1, body 1, return, get constructor, caught E, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, get constructor, caught E, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorCloseOnAThrow/observed", "called, t1, body 1, return, get constructor, t2, caught E, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, get constructor, t2, caught E, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorCloseOnAThrow/subclassed", "called, t1, body 1, return, t2, then, t3, t4, caught E, after, t5, resolved undefined, t6, t7, t8, t9", "called, t1, body 1, return, t2, then, t3, t4, caught E, after, t5, resolved {undefined,true}, t6, t7, t8, t9" },
        { "AnAwaitInAForAwaitIteratorCloseOnAThrow/native", "called, t1, body 1, return, t2, caught E, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "called, t1, body 1, return, t2, caught E, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitOfAForAwaitNextResult/poisoned", "get constructor, caught C, after, called, t1, resolved undefined, t2, t3, t4, t5, t6, t7, t8, t9", "get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitOfAForAwaitNextResult/observed", "get constructor, called, t1, body 0, get constructor, t2, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "get constructor, called, t1, body 0, get constructor, t2, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "AnAwaitOfAForAwaitNextResult/subclassed", "called, t1, then, t2, t3, body 0, t4, then, t5, t6, after, t7, resolved undefined, t8, t9", "called, t1, then, t2, t3, body 0, t4, then, t5, t6, after, t7, resolved {undefined,true}, t8, t9" },
        { "AnAwaitOfAForAwaitNextResult/native", "called, t1, body 0, t2, after, t3, resolved undefined, t4, t5, t6, t7, t8, t9", "called, t1, body 0, t2, after, t3, resolved {undefined,true}, t4, t5, t6, t7, t8, t9" },
        { "ABlocksAwaitUsing/poisoned", "body, dispose, get constructor, caught C, after, called, t1, resolved undefined, t2, t3, t4, t5, t6, t7, t8, t9", "body, dispose, get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "ABlocksAwaitUsing/observed", "body, dispose, get constructor, called, t1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "body, dispose, get constructor, called, t1, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "ABlocksAwaitUsing/subclassed", "body, dispose, called, t1, then, t2, t3, after, t4, resolved undefined, t5, t6, t7, t8, t9", "body, dispose, called, t1, then, t2, t3, after, t4, resolved {undefined,true}, t5, t6, t7, t8, t9" },
        { "ABlocksAwaitUsing/native", "body, dispose, called, t1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "body, dispose, called, t1, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "TheBodysAwaitUsing/poisoned", "body, dispose, get constructor, called, t1, rejected C, t2, t3, t4, t5, t6, t7, t8, t9", "body, dispose, get constructor, called, t1, rejected C, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "TheBodysAwaitUsing/observed", "body, dispose, get constructor, called, t1, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "body, dispose, get constructor, called, t1, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "TheBodysAwaitUsing/subclassed", "body, dispose, called, t1, then, t2, t3, t4, resolved undefined, t5, t6, t7, t8, t9", "body, dispose, called, t1, then, t2, t3, t4, resolved {undefined,true}, t5, t6, t7, t8, t9" },
        { "TheBodysAwaitUsing/native", "body, dispose, called, t1, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9", "body, dispose, called, t1, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
    };

    /// <summary>
    /// A site and a kind of promise, then the log as an async function. These sites are in an async generator too, but
    /// there a <c>for</c>-<c>of</c> disposes its iteration's <c>await using</c> resources without suspending, which is
    /// sebastienros/jint#4358; that half joins <see cref="InBothKinds"/> with its fix.
    /// </summary>
    public static TheoryData<string, string> InAnAsyncFunction => new()
    {
        { "AForOfAwaitUsing/poisoned", "body, dispose, get constructor, caught C, after, called, t1, resolved undefined, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AForOfAwaitUsing/observed", "body, dispose, get constructor, called, t1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9" },
        { "AForOfAwaitUsing/subclassed", "body, dispose, called, t1, then, t2, t3, after, t4, resolved undefined, t5, t6, t7, t8, t9" },
        { "AForOfAwaitUsing/native", "body, dispose, called, t1, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9" },
        { "AForAwaitOfAwaitUsing/poisoned", "called, t1, body, dispose, get constructor, caught C, after, t2, resolved undefined, t3, t4, t5, t6, t7, t8, t9" },
        { "AForAwaitOfAwaitUsing/observed", "called, t1, body, dispose, get constructor, t2, t3, after, t4, resolved undefined, t5, t6, t7, t8, t9" },
        { "AForAwaitOfAwaitUsing/subclassed", "called, t1, body, dispose, t2, then, t3, t4, t5, after, t6, resolved undefined, t7, t8, t9" },
        { "AForAwaitOfAwaitUsing/native", "called, t1, body, dispose, t2, t3, after, t4, resolved undefined, t5, t6, t7, t8, t9" },
    };

    /// <summary>
    /// A site only an async generator has and a kind of promise, then the log.
    /// </summary>
    public static TheoryData<string, string> InAnAsyncGenerator => new()
    {
        { "AYieldStarNextResult/poisoned", "next, get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResult/observed", "next, get constructor, called, t1, got v, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResult/subclassed", "next, called, t1, then, t2, t3, got v, after, t4, resolved {undefined,true}, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResult/native", "next, called, t1, got v, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResultThatYields/poisoned", "next, get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResultThatYields/observed", "next, get constructor, called, t1, t2, resolved {v,false}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResultThatYields/subclassed", "next, called, t1, then, t2, t3, t4, resolved {v,false}, t5, t6, t7, t8, t9" },
        { "AYieldStarNextResultThatYields/native", "next, called, t1, t2, resolved {v,false}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarReturnResult/poisoned", "called, t1, return 5, get constructor, caught C, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarReturnResult/observed", "called, t1, return 5, get constructor, t2, t3, resolved {5,true}, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarReturnResult/subclassed", "called, t1, return 5, t2, then, t3, t4, t5, resolved {5,true}, t6, t7, t8, t9" },
        { "AYieldStarReturnResult/native", "called, t1, return 5, t2, t3, resolved {5,true}, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarThrowResult/poisoned", "throw E, get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarThrowResult/observed", "throw E, get constructor, called, t1, got x, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYieldStarThrowResult/subclassed", "throw E, called, t1, then, t2, t3, got x, after, t4, resolved {undefined,true}, t5, t6, t7, t8, t9" },
        { "AYieldStarThrowResult/native", "throw E, called, t1, got x, after, t2, resolved {undefined,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYield/poisoned", "get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AYield/observed", "get constructor, called, t1, t2, resolved {1,false}, t3, t4, t5, t6, t7, t8, t9" },
        { "AYield/subclassed", "called, t1, then, t2, t3, t4, resolved {1,false}, t5, t6, t7, t8, t9" },
        { "AYield/native", "called, t1, t2, resolved {1,false}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnStatement/poisoned", "get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnStatement/observed", "get constructor, called, t1, t2, resolved {1,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnStatement/subclassed", "called, t1, then, t2, t3, t4, resolved {1,true}, t5, t6, t7, t8, t9" },
        { "AReturnStatement/native", "called, t1, t2, resolved {1,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnResumptionAtAYield/poisoned", "get constructor, caught C, after, called, t1, resolved {undefined,true}, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnResumptionAtAYield/observed", "get constructor, called, t1, t2, resolved {5,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnResumptionAtAYield/subclassed", "called, t1, then, t2, t3, t4, resolved {5,true}, t5, t6, t7, t8, t9" },
        { "AReturnResumptionAtAYield/native", "called, t1, t2, resolved {5,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnBeforeTheStart/poisoned", "get constructor, called, t1, rejected C, t2, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnBeforeTheStart/observed", "get constructor, called, t1, t2, resolved {5,true}, t3, t4, t5, t6, t7, t8, t9" },
        { "AReturnBeforeTheStart/subclassed", "called, t1, then, t2, t3, t4, resolved {5,true}, t5, t6, t7, t8, t9" },
        { "AReturnBeforeTheStart/native", "called, t1, t2, resolved {5,true}, t3, t4, t5, t6, t7, t8, t9" },
    };

    /// <summary>
    /// A module's own awaits: a top-level <c>await</c>, and the disposal of a module-level <c>await using</c> as the
    /// module body ends. The ladder is the module's own, so the log is the module's alone; the second column is how
    /// the module's evaluation ends.
    /// </summary>
    public static TheoryData<string, string, string> InAModule => new()
    {
        { "ATopLevelAwait/poisoned", "get constructor, caught C, after, t1, t2, t3, t4, t5, t6", "resolved" },
        { "ATopLevelAwait/observed", "get constructor, t1, got 1, after, t2, t3, t4, t5, t6", "resolved" },
        { "ATopLevelAwait/subclassed", "t1, then, t2, t3, got 1, after, t4, t5, t6", "resolved" },
        { "ATopLevelAwait/native", "t1, got 1, after, t2, t3, t4, t5, t6", "resolved" },
        { "AModulesAwaitUsing/poisoned", "t1, awaited, body, dispose, get constructor, t2, t3, t4, t5, t6", "rejected C" },
        // Node reads the constructor twice here as well.
        { "AModulesAwaitUsing/observed", "t1, awaited, body, dispose, get constructor, t2, t3, t4, t5, t6", "resolved" },
        { "AModulesAwaitUsing/subclassed", "t1, awaited, body, dispose, t2, then, t3, t4, t5, t6", "resolved" },
        { "AModulesAwaitUsing/native", "t1, awaited, body, dispose, t2, t3, t4, t5, t6", "resolved" },
        // A module whose only await is its `await using` is asynchronous too (sebastienros/jint#4367). Node reads the
        // constructor twice here as well.
        { "AModulesOnlyAwaitUsing/poisoned", "body, dispose, get constructor, t1, t2, t3, t4, t5, t6", "rejected C" },
        { "AModulesOnlyAwaitUsing/observed", "body, dispose, get constructor, t1, t2, t3, t4, t5, t6", "resolved" },
        { "AModulesOnlyAwaitUsing/subclassed", "body, dispose, t1, then, t2, t3, t4, t5, t6", "resolved" },
        { "AModulesOnlyAwaitUsing/native", "body, dispose, t1, t2, t3, t4, t5, t6", "resolved" },
    };

    private static readonly Dictionary<string, string> ModuleSites = new()
    {
        ["ATopLevelAwait"] =
            "const log = globalThis.moduleLog = []; const done = ladder(log, 6); try { log.push('got ' + await MAKE(log, 1)); } catch (e) { log.push('caught ' + show(e)); } log.push('after'); await done;",
        // The disposal awaited after the module body has already suspended once ...
        ["AModulesAwaitUsing"] =
            "const log = globalThis.moduleLog = []; ladder(log, 6); await null; log.push('awaited'); await using r = { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }; log.push('body');",
        // ... and as the module's first and only await.
        ["AModulesOnlyAwaitUsing"] =
            "const log = globalThis.moduleLog = []; ladder(log, 6); await using r = { [Symbol.asyncDispose]() { log.push('dispose'); return MAKE(log, 1); } }; log.push('body');",
    };

    [Theory(Timeout = 10000)]
    [MemberData(nameof(InBothKinds))]
    public void AnAwaitResolvesAPromiseThroughItsConstructor(string row, string asAFunction, string asAGenerator)
    {
        var body = Body(SitesInBothKinds, row);
        using var _ = new AssertionScope();
        Run("probe(log => (async function () { " + body + " }), it => it(), false);", TestContext.Current.CancellationToken)
            .Should().Be(asAFunction, row + ", in an async function");
        Run("probe(log => (async function* () { " + body + " })(), it => it.next(), false);", TestContext.Current.CancellationToken)
            .Should().Be(asAGenerator, row + ", in an async generator");
    }

    [Theory(Timeout = 10000)]
    [MemberData(nameof(InAnAsyncFunction))]
    public void AnAsyncFunctionResolvesAPromiseThroughItsConstructor(string row, string expected)
    {
        Run("probe(log => (async function () { " + Body(SitesInBothKinds, row) + " }), it => it(), false);", TestContext.Current.CancellationToken)
            .Should().Be(expected, row);
    }

    [Theory(Timeout = 10000)]
    [MemberData(nameof(InAnAsyncGenerator))]
    public void AnAsyncGeneratorResolvesAPromiseThroughItsConstructor(string row, string expected)
    {
        var (site, kind) = Split(row);
        var (body, request, started) = SitesInAnAsyncGenerator[site];
        Run("probe(log => (async function* () { " + body.Replace("MAKE", kind) + " })(), (it, log) => "
            + request.Replace("MAKE", kind) + ", " + (started ? "true" : "false") + ");", TestContext.Current.CancellationToken)
            .Should().Be(expected, row);
    }

    [Theory(Timeout = 10000)]
    [MemberData(nameof(InAModule))]
    public void AModuleResolvesAPromiseThroughItsConstructor(string row, string expectedLog, string expectedOutcome)
    {
        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Modules.Add("m", Prelude + Body(ModuleSites, row));

        string outcome;
        try
        {
            engine.Modules.Import("m");
            outcome = "resolved";
        }
        catch (JavaScriptException e)
        {
            outcome = "rejected " + e.Error;
        }

        // The module's ladder may still have steps queued once its evaluation has settled; a script run drains them.
        engine.Evaluate("0");
        using var _ = new AssertionScope();
        engine.Evaluate("moduleLog.join(', ')").AsString().Should().Be(expectedLog, row);
        outcome.Should().Be(expectedOutcome, row);
    }

    /// <summary>
    /// The lane that awaits an untouched promise without reading its <c>constructor</c> trusts what it last saw on
    /// <c>Promise.prototype</c>, so every way of changing the <c>constructor</c> an await reads, after an await has
    /// warmed that lane, must be seen by the next await. Every expected answer is Node 24's.
    /// </summary>
    [Theory(Timeout = 10000)]
    [InlineData("Promise.prototype.constructor = Other;", "other")]
    [InlineData("Object.defineProperty(Promise.prototype, 'constructor', { value: Other });", "other")]
    // The await reads the getter, and so does the then() a wrapping %Promise% calls on p.
    [InlineData("Object.defineProperty(Promise.prototype, 'constructor', { get() { if (this === p) log.push('get'); return Other; } });", "get, get, other")]
    [InlineData("Object.defineProperty(Promise.prototype, 'constructor', { get() { if (this === p) log.push('get'); return Promise; } });", "get, same")]
    [InlineData("delete Promise.prototype.constructor;", "other")]
    [InlineData("Promise.prototype.unrelated = 1;", "same")]
    [InlineData("Promise.prototype.constructor = Other; Promise.prototype.constructor = Promise;", "same")]
    [InlineData("Object.setPrototypeOf(p, Object.create(Promise.prototype));", "same")]
    [InlineData("Object.setPrototypeOf(p, Object.create(Promise.prototype, { constructor: { value: Other } }));", "other")]
    [InlineData("p.constructor = Other;", "other")]
    [InlineData("p.unrelated = 1;", "same")]
    // Routes to the same write that end in another method of the engine. Only a plain function's assignment, which nothing
    // can suspend, stores through the cache of the member it writes.
    [InlineData("(() => { Promise.prototype.constructor = Other; })();", "other")]
    [InlineData("const set = c => { Promise.prototype.constructor = c; }; for (const c of [Promise, Promise, Other]) { set(c); if (c === Promise) await Promise.resolve(0); }", "other")]
    [InlineData("Object.assign(Promise.prototype, { constructor: Other });", "other")]
    [InlineData("Reflect.set({}, 'constructor', Other, Promise.prototype);", "other")]
    // An await between a change that is undone and the next one warms the lane again, if it still can be.
    [InlineData("const set = c => { Promise.prototype.constructor = c; }; set(Other); set(Promise); await Promise.resolve(0); set(Other);", "other")]
    [InlineData("const set = c => { Promise.prototype.constructor = c; }; delete Promise.prototype.constructor; set(Promise); await Promise.resolve(0); set(Other);", "other")]
    [InlineData("Object.defineProperty(Promise.prototype, 'constructor', { get() { return Promise; } }); Object.defineProperty(Promise.prototype, 'constructor', { value: Promise, writable: true }); await Promise.resolve(0); (() => { Promise.prototype.constructor = Other; })();", "other")]
    [InlineData("Promise.prototype[0] = 1; await Promise.resolve(0); (() => { Promise.prototype.constructor = Other; })();", "other")]
    public void ChangingTheConstructorIsSeenByTheNextAwait(string change, string expected)
    {
        // A promise awaited as it is resumes the await before a job queued after it, and one wrapped in a new %Promise%
        // after it, so the order of the two says which of the two the await did.
        var script = """
            (async () => {
              const log = [];
              function Other() {}
              await Promise.resolve(0);
              const p = Promise.resolve(1);
              CHANGE
              const a = (async () => { await p; log.push('awaited'); })();
              const b = Promise.resolve().then(() => log.push('queued'));
              await a;
              await b;
              const order = log.filter(e => e !== 'get');
              return log.filter(e => e === 'get').concat(order[0] === 'awaited' ? 'same' : 'other').join(', ');
            })();
            """.Replace("CHANGE", change);

        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Evaluate(script).UnwrapIfPromise().AsString().Should().Be(expected);
    }

    /// <summary>
    /// <see cref="ChangingTheConstructorIsSeenByTheNextAwait"/> for a host, which can store a descriptor on
    /// <c>Promise.prototype</c> without a [[DefineOwnProperty]].
    /// </summary>
    [Fact(Timeout = 10000)]
    public void AConstructorAHostStoresIsSeenByTheNextAwait()
    {
        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("same");

        engine.Evaluate("Promise.prototype").AsObject().FastSetDataProperty("constructor", engine.Evaluate("(function Other() {})"));

        engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("other");
    }

    /// <summary>
    /// A definition reads the value before it writes it, and a host's lazy value is read by code that may await. What that
    /// await finds untouched no longer is once the definition has written.
    /// </summary>
    [Fact(Timeout = 10000)]
    public void AConstructorWhoseLazyValueAwaitsIsSeenByTheNextAwait()
    {
        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("same");

        var lazy = PropertyDescriptor.CreateLazy(engine, static e =>
        {
            e.Evaluate("(async () => { await Promise.resolve(0); })();");
            return e.Evaluate("(function Other() {})");
        }, PropertyFlag.NonEnumerable);
        engine.Evaluate("Promise.prototype").AsObject().DefineOwnProperty("constructor", lazy).Should().BeTrue();

        engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("other");
    }

    /// <summary>
    /// The lane answers what the full check does, so every other test passes without it. This one fails when an await no
    /// longer remembers an untouched <c>Promise.prototype</c>, which turns the lane off.
    /// </summary>
    [Fact(Timeout = 10000)]
    public void AnAwaitRemembersAnUntouchedPromisePrototype()
    {
        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Evaluate("(async () => { await Promise.resolve(0); })();").UnwrapIfPromise();

        var remembered = engine._untouchedPromisePrototype;
        remembered.Should().BeSameAs(engine.Realm.Intrinsics.Promise.PrototypeObject);
        remembered!.IsAsLastFoundUntouched.Should().BeTrue();

        engine.Evaluate("Promise.prototype.constructor = Promise;");
        remembered.IsAsLastFoundUntouched.Should().BeFalse();
    }

    /// <summary>
    /// A promise with no prototype has no <c>constructor</c>, so it is wrapped, and with no <c>then</c> either it is what
    /// the wrapper is fulfilled with, whether or not an await has found an untouched <c>Promise.prototype</c> before.
    /// </summary>
    [Theory(Timeout = 10000)]
    [InlineData("")]
    [InlineData("await Promise.resolve(0);")]
    public void APromiseWithoutAPrototypeIsWrapped(string before)
    {
        var engine = new Engine(options => options.CancellationToken(TestContext.Current.CancellationToken));
        engine.Evaluate("(async () => { const p = Object.setPrototypeOf(Promise.resolve(1), null); " + before + " return (await p) === p; })();")
            .UnwrapIfPromise().AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// A promise made in another realm inherits that realm's <c>Promise.prototype</c>, so its <c>constructor</c> is not
    /// the <c>%Promise%</c> the await resolves against, and the await wraps it, as Node does a promise from another
    /// <c>vm</c> context.
    /// </summary>
    [Theory(Timeout = 10000)]
    [InlineData(true, "other")]
    [InlineData(false, "same")]
    public void APromiseFromAnotherRealmIsWrapped(bool fromTheOtherRealm, string expected)
    {
        var host = new RealmHost();
        var engine = new Engine(options =>
        {
            options.UseHostFactory(_ => host);
            options.CancellationToken(TestContext.Current.CancellationToken);
        });
        var other = host.CreateAdditionalRealm();
        engine.SetValue("p", fromTheOtherRealm
            ? WithRealm(engine, other, scoped => scoped.Evaluate("Promise.resolve(1)"))
            : engine.Evaluate("Promise.resolve(1)"));

        engine.Evaluate(AwaitOrder("p")).UnwrapIfPromise().AsString().Should().Be(expected);
    }

    /// <summary>
    /// <see cref="APromiseFromAnotherRealmIsWrapped"/>, from the realm created last: awaits of the first realm's promises
    /// have warmed the lane before the other realm exists, and that realm wraps them all the same, before and after the
    /// first realm awaits again.
    /// </summary>
    [Fact(Timeout = 10000)]
    public void ARealmCreatedAfterAnAwaitWrapsThePromisesOfTheFirst()
    {
        var host = new RealmHost();
        var engine = new Engine(options =>
        {
            options.UseHostFactory(_ => host);
            options.CancellationToken(TestContext.Current.CancellationToken);
        });
        engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("same");
        var p = engine.Evaluate("Promise.resolve(1)");

        var other = host.CreateAdditionalRealm();
        other.GlobalObject.Set("p", p);

        using var _ = new AssertionScope();
        for (var i = 0; i < 2; i++)
        {
            WithRealm(engine, other, scoped => scoped.Evaluate(AwaitOrder("p")).UnwrapIfPromise()).AsString().Should().Be("other");
            WithRealm(engine, other, scoped => scoped.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise()).AsString().Should().Be("same");
            engine.Evaluate(AwaitOrder("Promise.resolve(1)")).UnwrapIfPromise().AsString().Should().Be("same");
        }
    }

    /// <summary>
    /// A disposal that has to await more than once resolves every await against the <c>%Promise%</c> of the realm whose
    /// resources it disposes, not the running one. Its first await runs in the body's own execution context, but each
    /// later one runs in the reaction job of the await before it, and here that job is started from the principal
    /// realm: <c>b</c>'s result is a promise only released from there. Resolving <c>a</c>'s result against the
    /// principal realm would take that realm's own native promise for a foreign one and wrap it, two microtasks later.
    /// Every expected log is Node 24's, with a <c>vm</c> context as the other realm.
    /// </summary>
    [Theory(Timeout = 10000)]
    [InlineData("(async function () { USING log.push('body'); })().then(() => log.push('settled'));")]
    [InlineData("(async function* () { USING log.push('body'); })().next().then(() => log.push('settled'));")]
    [InlineData("var s = new AsyncDisposableStack(); s.use(a()); s.use(b()); log.push('body'); s.disposeAsync().then(() => log.push('settled'));")]
    public void ADisposalAwaitsInTheRealmItBelongsTo(string body)
    {
        var host = new RealmHost();
        var engine = new Engine(options =>
        {
            options.UseHostFactory(_ => host);
            options.CancellationToken(TestContext.Current.CancellationToken);
        });
        var other = host.CreateAdditionalRealm();
        WithRealm(engine, other, scoped => scoped.Execute("""
            var log = [];
            var release;
            var gate = new Promise(r => release = r);
            function a() { return { [Symbol.asyncDispose]() { log.push('dispose a'); return Promise.resolve(); } }; }
            function b() { return { [Symbol.asyncDispose]() { log.push('dispose b'); return gate; } }; }
            """ + body.Replace("USING", "await using x = a(); await using y = b();")));
        engine.SetValue("otherGlobal", other.GlobalObject);

        engine.Evaluate(Prelude + """
            (async () => {
              const log = otherGlobal.log;
              log.push('release');
              otherGlobal.release();
              await ladder(log, 6);
              return log.join(', ');
            })();
            """).UnwrapIfPromise().AsString()
            .Should().Be("body, dispose b, release, dispose a, t1, t2, settled, t3, t4, t5, t6");
    }

    private sealed class RealmHost : Host
    {
        public Realm CreateAdditionalRealm() => base.CreateRealm();
    }

    /// <summary>
    /// Runs <paramref name="action"/> with <paramref name="realm"/>'s global execution context on top of the stack, so
    /// what it evaluates is made in that realm. 4.x has no <c>Engine.Advanced.WithRealm</c> (sebastienros/jint#3955).
    /// </summary>
    private static T WithRealm<T>(Engine engine, Realm realm, Func<Engine, T> action)
    {
        engine.EnterExecutionContext(realm.GlobalEnv, realm.GlobalEnv, realm, privateEnvironment: null, strict: false);
        try
        {
            return action(engine);
        }
        finally
        {
            engine.LeaveExecutionContext();
        }
    }

    /// <summary>
    /// A script that answers whether an await takes <paramref name="promise"/> as it is (<c>same</c>) or wraps it
    /// (<c>other</c>), told by the job queued right after the await: it runs after the one and before the other.
    /// </summary>
    private static string AwaitOrder(string promise) => """
        (async () => {
          const log = [];
          const p1 = PROMISE;
          const a = (async () => { await p1; log.push('awaited'); })();
          const b = Promise.resolve().then(() => log.push('queued'));
          await a;
          await b;
          return log[0] === 'awaited' ? 'same' : 'other';
        })();
        """.Replace("PROMISE", promise);

    private static string Body(Dictionary<string, string> sites, string row)
    {
        var (site, kind) = Split(row);
        return sites[site].Replace("MAKE", kind);
    }

    private static (string Site, string Kind) Split(string row)
    {
        var slash = row.IndexOf('/');
        return (row.Substring(0, slash), row.Substring(slash + 1));
    }

    private static string Run(string script, CancellationToken cancellationToken)
    {
        var engine = new Engine(options => options.CancellationToken(cancellationToken));
        return engine.Evaluate(Prelude + script).UnwrapIfPromise().AsString();
    }
}
