#nullable enable

using System.Collections;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch does not have to reach the host. A function of the host can clean up in a
/// <c>finally</c> that fails too, and then the error of the clean-up takes its place. Nothing was interrupted in that case,
/// so everything goes on as after that error alone.
/// </summary>
public class HostReplacedInterruptionTests
{
    /// <summary>
    /// A script that calls <c>act()</c> where the engine has something to settle when an exception comes. <c>show</c> records
    /// how a promise ends.
    /// </summary>
    public sealed record Shape(string Name, string Script)
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("async function", "show((async () => { await null; act(); return 5; })());"),
        new("async function that awaits again", "show((async () => { await null; act(); await null; return 5; })());"),
        new("then", "show(Promise.resolve(1).then(() => { act(); return 5; }));"),
        new("then of a subclass", """
            class Sub extends Promise {
                constructor(executor) {
                    super((resolve, reject) => executor(resolve, e => { record('rejects with ' + e); reject(e); }));
                }
            }
            show(Sub.resolve(1).then(() => { act(); return 5; }));
            """),
        new("then method", "show(Promise.resolve({ then(resolve) { act(); resolve(5); } }));"),
        new("then method that resolves later", """
            let later;
            show(Promise.resolve({ then(resolve) { act(); later = resolve; } }));
            Promise.resolve().then(() => { }).then(() => later(5));
            """),
        new("then getter", "show(new Promise(resolve => resolve({ get then() { act(); } })).then(() => 5));"),
        new("disposal", "show((async () => { await using r = { [Symbol.asyncDispose]() { act(); } }; return 5; })());"),
        new("disposal after an await", """
            show((async () => {
                await using second = { [Symbol.asyncDispose]() { act(); } }, first = { async [Symbol.asyncDispose]() { } };
                return 5;
            })());
            """),
        new("disposal after a throw", """
            show((async () => { await using r = { [Symbol.asyncDispose]() { act(); } }; throw new Error('of the body'); })());
            """),

        new("async generator", """
            const g = (async function* () { act(); yield 5; })();
            show(g.next()); show(g.next()); show(g.next());
            """),
        new("async generator after an await", """
            const g = (async function* () { await null; act(); yield 5; })();
            show(g.next()); show(g.next()); show(g.next());
            """),
        new("async generator, answer", """
            const g = (async function* () { yield 5; yield 6; })();
            let first = true;
            Object.defineProperty(Object.prototype, 'then', {
                configurable: true,
                get() { if (first && 'done' in this) { first = false; act(); } },
            });
            show(g.next()); show(g.next()); show(g.next());
            """),
        new("async generator, answer while the host waits", """
            let answers = 0;
            Object.defineProperty(Object.prototype, 'then', {
                configurable: true,
                get() {
                    if (!Object.hasOwn(this, 'done')) { return; }
                    if (++answers === 1) { act(); }
                    if (answers === 2) { waitFor(later()); }
                },
            });
            const request = i => g.next().then(() => record('answer ' + i));
            const g = (async function* () { for (let i = 1; i < 4; i++) { request(i); } })();
            request(0);
            """),
        new("async generator, return at a yield", """
            const g = (async function* () { try { yield 5; } finally { record('finally'); } })();
            show(g.next()); show(g.return(acts())); show(g.next());
            """),
        new("async generator, return before the start", """
            const g = (async function* () { yield 5; })();
            show(g.return(acts())); show(g.next());
            """),
        new("async generator, result of a delegate", """
            const inner = {
                [Symbol.asyncIterator]() { return this; },
                next() { return { get done() { act(); return true; }, value: 5 }; },
            };
            const g = (async function* () { yield yield* inner; })();
            show(g.next()); show(g.next());
            """),
        new("async generator, return of a delegate of the host", """
            const g = (async function* () { yield* numbers; })();
            show(g.next()); show(g.return(5)); show(g.next());
            """),

        new("async generator, return of a delegate of the host with a result", """
            Object.getPrototypeOf(numbers[Symbol.iterator]()).return = value => ({ value, done: true });
            const g = (async function* () { yield* numbers; })();
            show(g.next()); show(g.return(5)); show(g.next());
            """),

        new("Array.fromAsync", "show(Array.fromAsync([1, 2], async x => { act(); return x; }));"),
        new("Array.fromAsync of an array-like", "show(Array.fromAsync({ length: 2, 0: 1, 1: 2 }, x => { act(); return x; }));"),
        new("async iterator helper", """
            const helper = (async function* () { yield 5; yield 6; })().map(async x => { act(); return x; });
            show(helper.next()); Promise.resolve().then(async () => { for (let i = 0; i < 20; i++) { await null; } show(helper.next()); });
            """),
        new("async iterator helper, first call of its source", """
            const source = { __proto__: AsyncIterator.prototype, next() { act(); return { value: 5 }; }, return() { record('closed'); return { }; } };
            const helper = source.take(2);
            show(helper.next()); Promise.resolve().then(async () => { for (let i = 0; i < 20; i++) { await null; } show(helper.next()); });
            """),
        new("async iterator, closed", """
            const source = { __proto__: AsyncIterator.prototype, next() { return { value: 5 }; }, return() { act(); return { }; } };
            show(source.find(() => true)); show(source.take(0).next());
            """),
        new("async flatMap, return of the inner iterator", """
            const source = { __proto__: AsyncIterator.prototype, next() { return { value: 1 }; }, return() { record('closed'); return {}; } };
            const flat = source.flatMap(() => ({ next() { return { value: 5 }; }, return() { act(); return {}; } }));
            show(flat.next().then(() => flat.return()));
            """),
        new("for await over promises of a sync iterator", """
            const promises = [acts(), 6].values();
            const source = {
                [Symbol.iterator]() { return this; },
                next() { return promises.next(); },
                return() { record('closed'); return {}; },
            };
            show((async () => { for await (const x of source) { record(x); } return 5; })());
            """),
        new("forEach of an async iterator", "show((async function* () { yield 5; yield 6; })().forEach(() => { act(); }));"),

#if NET8_0_OR_GREATER
        new("pull", "show(new ReadableStream({ pull(c) { act(); c.enqueue(5); } }).getReader().read());"),
        new("size of a source", """
            let controller;
            const r = new ReadableStream({ start(c) { controller = c; } }, { highWaterMark: 1, size() { act(); return 1; } }).getReader();
            try { controller.enqueue(5); } catch (e) { record('thrown ' + e); }
            show(r.read());
            """),
        new("done of an iterable behind a stream", """
            const values = { [Symbol.asyncIterator]() { return this; }, next() { return { get done() { act(); return false; }, value: 5 }; } };
            show(ReadableStream.from(values).getReader().read());
            """),
        new("write", """
            const w = new WritableStream({ write() { act(); } }).getWriter();
            show(w.write(1)); show(w.write(2)); show(w.close());
            """),
#endif

        new("import", "show(import('acts'));"),
        new("import of a module that awaits", "show(import('awaitsAndActs'));"),
        new("import of a module that acts and awaits", "show(import('actsAndAwaits'));"),
        new("import of modules that wait for another", "show(import('waits')); show(import('waitsToo'));"),
        new("import of a module that disposes", "show(import('disposes'));"),

        new("for-of in a generator", """
            const g = (function* () { for (const x of [1, 2]) { yield x; act(); yield -x; } })();
            try { for (let i = 0; i < 6; i++) { record(JSON.stringify(g.next())); } } catch (e) { record('thrown ' + e); }
            """),
        new("for-of in an async function", """
            let turns = 0;
            show((async () => {
                for (const x of [1, 2]) {
                    if (++turns > 6) { throw new Error('starts over'); }
                    await null; act(); await null; record(x);
                }
                return 5;
            })());
            """),
        new("for await in an async function", """
            let turns = 0;
            show((async () => {
                for await (const x of [1, 2]) {
                    if (++turns > 6) { throw new Error('starts over'); }
                    await null; act(); await null; record(x);
                }
                return 5;
            })());
            """),
        new("array pattern in a generator", """
            const values = {
                [Symbol.iterator]() { return this; },
                next() { return { done: false }; },
                return() { throw new Error('of return'); },
            };
            const g = (function* () { const [x = (yield 1, act(), 5)] = values; return x; })();
            try { g.next(); record(JSON.stringify(g.next())); } catch (e) { record('thrown ' + e); }
            """),

        // The host gets the exception of its function in return(), also when another one was on its way before.
        new("for-of that an error closes", "record(outcomeOf(() => { for (const x of failing) { act(); throw new Error('of the body'); } }));"),
        new("for-of that an error of its head closes", "record(outcomeOf(() => { for (const { y = actAndThrow() } of failing); }));"),
        new("array pattern that an error closes", "record(outcomeOf(() => { const [{ y = actAndThrow() }] = failing; }));"),
        new("built-in that an error closes", "record(outcomeOf(() => Array.from(failing, actAndThrow)));"),
        new("for-of that a break closes", "record(outcomeOf(() => { for (const x of failing) { act(); break; } }));"),
        new("array pattern that ends closes", "record(outcomeOf(() => { const [{ y = act() }] = failing; }));"),

        // act() runs while a completion of the script is on its way as an exception.
        new("return in a pattern", "leave(function* () { [o[yield 1]] = closing(act); record('goes on'); });"),
        new("return in a pattern in a block of its own", """
            leave(function* () { try { [o[yield 1]] = closing(act); } finally { record('finally'); } });
            """),
        new("return in a pattern in a pattern", "leave(function* () { [[o[yield 1]]] = closing(throws, closing(act)); });"),
        new("return in a pattern in a loop", "leave(function* () { for (const x of closing(throws)) [o[yield 1]] = closing(act); });"),
        new("return in the body of a loop", "leave(function* () { for (const x of closing(act)) o.a = 1 + (yield 1); record('goes on'); });"),
        new("return in the body of a loop in a loop", """
            leave(function* () { for (const x of closing(throws)) for (const y of closing(act)) o.a = 1 + (yield 1); });
            """),
        new("return in a loop with a resource", "leave(function* () { for (using r of [resource]) [o[yield 1]] = closing(act); });"),
        new("return in the head of a loop with a resource", """
            leave(function* () { for (using r = resource; [o[yield 1]] = closing(act);) { record('goes on'); } });
            """),
        new("return in a catch parameter", """
            leave(function* () {
                try { throw closing(act); } catch ([{ x = yield 1 }]) { record('goes on'); } finally { record('finally'); }
            });
            """),
        new("return in a pattern in an async loop", """
            const g = (async function* () { for await (const x of closing(throws)) [o[yield 1]] = closing(act); })();
            show(g.next()); show(g.return(5)); show(g.next());
            """),

        new("error through the host", """
            try { actsAfter(throws); } catch (e) { record('caught ' + e); } finally { record('finally'); }
            """),
        new("error through the host in a longer block", """
            try { record('starts'); actsAfter(throws); } catch (e) { record('caught ' + e); } finally { record('finally'); }
            """),
        new("error through the host in a loop with a resource", """
            try { for (using r of [resource]) actsAfter(throws); } catch (e) { record('caught ' + e); }
            """),
        new("error through the host in the head of a loop with a resource", """
            try { for (using r = resource; actsAfter(throws);) { } } catch (e) { record('caught ' + e); }
            """),
        new("error through the host in a catch parameter", """
            try {
                try { throw {}; } catch ({ x = actsAfter(throws) }) { } finally { record('finally'); }
            } catch (e) { record('caught ' + e); }
            """),
        new("error through the host in an async loop", """
            show((async () => { for await (const x of closing(() => record('closed'))) actsAfter(throws); })());
            """),

        // The engine calls the function of the host itself, with no statement of the script in between.
        new("error through the host in then", "show(Promise.resolve(1).then(actsAfter.bind(null, throws)));"),
        new("error through the host in a then method", "show(Promise.resolve({ then: actsAfter.bind(null, throws) }));"),
        new("error through the host in a then getter", """
            show(new Promise(resolve => resolve(Object.defineProperty({}, 'then', { get: actsAfter.bind(null, throws) }))));
            """),
        new("error through the host after an await", "show((async () => (await null, actsAfter(throws)))());"),
        new("error through the host in Array.fromAsync", """
            show(Array.fromAsync(closing(() => record('closed')), actsAfter.bind(null, throws)));
            """),
        new("error through the host in an async map", """
            const source = {
                async next() { return { done: false, value: 1 }; },
                async return() { record('closed'); return {}; },
            };
            show(AsyncIterator.prototype.map.call(source, actsAfter.bind(null, throws)).next());
            """),
        new("error through the host in an async reduce", """
            const source = {
                async next() { return { done: false, value: 1 }; },
                async return() { record('closed'); return {}; },
            };
            show(AsyncIterator.prototype.reduce.call(source, actsAfter.bind(null, throws), 0));
            """),
        new("error through the host in the return of an async generator", """
            const value = () => Object.defineProperty(Promise.resolve(5), 'constructor', { get: actsAfter.bind(null, throws) });
            const started = (async function* () { yield 5; })(), fresh = (async function* () { yield 5; })();
            show(started.next()); show(started.return(value())); show(started.next());
            show(fresh.return(value())); show(fresh.next());
            """),
        new("error through the host in the result of a delegate", """
            const inner = {
                [Symbol.asyncIterator]() { return this; },
                next() { return Object.defineProperty({ value: 5 }, 'done', { get: actsAfter.bind(null, throws) }); },
            };
            const g = (async function* () { yield* inner; })();
            show(g.next()); show(g.next());
            """),
        new("error through the host in a module", "show(import('throwsThroughHost'));"),
        new("error through the host in a module that awaits", "show(import('awaitsAndThrowsThroughHost'));"),

        // Every built-in below rejects a promise with the error, or goes on with it. throwsThere has no statement of the script
        // around it either.
        new("error through the host in Array.fromAsync, method of the source", "show(Array.fromAsync(getter(Symbol.asyncIterator)));"),
        new("error through the host in Array.fromAsync, done of a result", "show(Array.fromAsync({ __proto__: asyncSteps, [Symbol.asyncIterator]() { return this; }, next() { return getter('done'); } }));"),
        new("error through the host in Array.fromAsync, length of the result", "show(Array.fromAsync.call(function () { return Object.defineProperty({}, 'length', { set: throwsThere }); }, [1]));"),
        new("error through the host in Array.fromAsync of an array-like, length of the result", "show(Array.fromAsync.call(function () { return Object.defineProperty({}, 'length', { set: throwsThere }); }, { length: 0 }));"),
        new("error through the host in Array.fromAsync of an array-like, length", "show(Array.fromAsync(getter('length')));"),
        new("error through the host in Array.fromAsync of an array-like, element", "show(Array.fromAsync(getter('0', { length: 1 })));"),
        new("error through the host in Array.fromAsync of an array-like, callback", "show(Array.fromAsync({ length: 1, 0: 1 }, throwsThere));"),
        new("error through the host in Array.fromAsync of an array-like, element of the result", "show(Array.fromAsync.call(function () { return new Proxy({}, { defineProperty: throwsThere }); }, { length: 1, 0: 1 }, x => x));"),

        new("error through the host in a synchronous delegate, next", """
            const g = (async function* () { yield* { __proto__: steps, next: throwsThere }; })();
            show(g.next()); show(g.next());
            """),
        new("error through the host in a synchronous delegate, done of a result", """
            const g = (async function* () { yield* { __proto__: steps, next() { return getter('done'); } }; })();
            show(g.next()); show(g.next());
            """),
        new("error through the host in a synchronous delegate, getter of return", """
            const g = (async function* () { yield* getter('return', { __proto__: steps }); })();
            show(g.next()); show(g.return(5)); show(g.next());
            """),
        new("error through the host in a synchronous delegate, return", """
            const g = (async function* () { yield* { __proto__: steps, return: throwsThere }; })();
            show(g.next()); show(g.return(5)); show(g.next());
            """),
        new("error through the host in a synchronous delegate, getter of throw", """
            const g = (async function* () { yield* getter('throw', { __proto__: steps }); })();
            show(g.next()); show(g.throw(5)); show(g.next());
            """),
        new("error through the host in a synchronous delegate, throw", """
            const g = (async function* () { yield* { __proto__: steps, throw: throwsThere }; })();
            show(g.next()); show(g.throw(5)); show(g.next());
            """),
        new("error through the host in a synchronous delegate, return in place of throw", """
            const g = (async function* () { yield* { __proto__: steps, return: throwsThere }; })();
            show(g.next()); show(g.throw(5)); show(g.next());
            """),

        new("error through the host in the source of an async helper", "show(asyncHelpers.map.call({ __proto__: asyncSteps, next: throwsThere }, x => x).next());"),
        new("error through the host in done for an async helper", "show(asyncHelpers.map.call({ __proto__: asyncSteps, next() { return getter('done'); } }, x => x).next());"),
        new("error through the host in value for an async helper", "show(asyncHelpers.map.call({ __proto__: asyncSteps, next() { return getter('value', { done: false }); } }, x => x).next());"),
        new("error through the host in done for toArray of an async iterator", "show(asyncHelpers.toArray.call({ __proto__: asyncSteps, next() { return getter('done'); } }));"),
        new("error through the host in return after find of an async iterator", "show(asyncHelpers.find.call({ __proto__: asyncSteps, return: throwsThere }, () => true));"),
        new("error through the host in next of a wrapped async iterator", "show(AsyncIterator.from({ next: throwsThere }).next());"),
        new("error through the host in return of a wrapped async iterator", "show(AsyncIterator.from({ next() { }, return: throwsThere }).return());"),
        new("error through the host in the disposal of an async iterator, getter", "show(asyncHelpers[Symbol.asyncDispose].call(getter('return')));"),
        new("error through the host in the disposal of an async iterator", "show(asyncHelpers[Symbol.asyncDispose].call({ return: throwsThere }));"),
        new("error through the host in the disposal of an async iterator, promise", "show(asyncHelpers[Symbol.asyncDispose].call({ return: poisoned }));"),
        new("error through the host in Iterator.zip", "const z = Iterator.zip([{ __proto__: steps, return() { record('closed'); return {}; } }, { __proto__: steps, return: throwsThere }]); z.next(); record(outcomeOf(() => z.return()));"),

        new("error through the host in an executor", "show(new Promise(throwsThere));"),
        new("error through the host in Promise.try", "show(Promise.try(throwsThere));"),
        new("error through the host in resolve for Promise.all", "show(Promise.all.call(getter('resolve', class extends Promise { }), []));"),
        new("error through the host in the iterator of Promise.all", "show(Promise.all(getter(Symbol.iterator)));"),
        new("error through the host in next for Promise.all", "show(Promise.all({ __proto__: steps, next: throwsThere }));"),
        new("error through the host in resolve for Promise.allKeyed", "show(Promise.allKeyed.call(getter('resolve', class extends Promise { }), {}));"),
        new("error through the host in a value of Promise.allKeyed", "show(Promise.allKeyed(getter('a')));"),
        new("error through the host in resolve for Promise.allSettledKeyed", "show(Promise.allSettledKeyed.call(getter('resolve', class extends Promise { }), {}));"),
        new("error through the host in a value of Promise.allSettledKeyed", "show(Promise.allSettledKeyed(getter('a')));"),

        new("error through the host in an async function of an expression", "show((async () => throwsThere())());"),
        new("error through the host in the specifier of an import", "show(import({ toString: throwsThere }));"),
        new("error through the host in a disposal", "try { (() => { using r = { [Symbol.dispose]: throwsThere }; })(); } catch (e) { record('caught ' + e); }"),
        new("error through the host in a synchronous disposal that is awaited", "show((async () => { await using r = { [Symbol.dispose]: throwsThere }; return 5; })());"),
        new("error through the host in the promise of a disposal", "show((async () => { await using r = { [Symbol.asyncDispose]: poisoned }; return 5; })());"),
        new("error through the host in the promise of a disposal in a block", "show((async () => { { await using r = { [Symbol.asyncDispose]: poisoned }; } return 5; })());"),
        new("error through the host in the promise of a disposal in a block of an async generator", "show((async function* () { { await using r = { [Symbol.asyncDispose]: poisoned }; } yield 5; })().next());"),
        new("error through the host in the promise of return after an async loop", "show((async () => { for await (const x of { __proto__: asyncSteps, [Symbol.asyncIterator]() { return this; }, return: poisoned }) { break; } return 5; })());"),
        new("error through the host in a function of another realm", "record(outcomeOf(() => new ShadowRealm().evaluate('f => { f(); }')(throwsThere)));"),

#if NET8_0_OR_GREATER
        new("error through the host in pull", "show(new ReadableStream({ pull: throwsThere }).getReader().read());"),
        new("error through the host in cancel", "show(new ReadableStream({ cancel: throwsThere }).cancel());"),
        new("error through the host in next of an iterable behind a stream", "show(ReadableStream.from({ __proto__: asyncSteps, [Symbol.asyncIterator]() { return this; }, next: throwsThere }).getReader().read());"),
        new("error through the host in write", "show(new WritableStream({ write: throwsThere }).getWriter().write(1));"),
        new("error through the host in transform", """
            const t = new TransformStream({ transform: throwsThere });
            show(t.readable.getReader().read()); show(t.writable.getWriter().write(1));
            """),
#endif

        // The same clean-up in a member of a .NET object.
        new("error through a delegate", Caught("runs(throws, act)")),
        new("error through a delegate with one parameter", Caught("runsOne(throws)")),
        new("error through a delegate with three parameters", Caught("runsThree(throws, act, 1)")),
        new("error through a method", Caught("members(throws, act).Method()")),
        new("error through a generic method", Caught("members(throws, act).Generic(1)")),
        new("error through a method with an optional parameter", Caught("members(throws, act).Optional()")),
        new("error through a getter", Caught("members(throws, act).Value")),
        new("error through a getter of an enum", Caught("members(throws, act).Day")),
        new("error through a setter", Caught("members(throws, act).Value = 1")),
        new("error through an indexer", Caught("bag(throws, act).x")),
        new("error through the setter of an indexer", Caught("bag(throws, act).x = 1")),
        new("error through a constructor", Caught("new Made(throws, act)")),

        // An enumerator of the host that fails and then cleans up.
        new("error of a step of an enumerator", "record(outcomeOf(() => { for (const x of failsInStep(act)) { } }));"),
        // A built-in that the host calls itself: no statement of the script makes a JavaScriptException of its error.
        new("error of a built-in that the host calls", "record(outcomeOf(Array.from.bind(null, failsToConvert(Symbol(), act))));"),
        new("error of the disposal of an enumerator", "record(outcomeOf(() => { for (const x of failsInDispose(act)) { break; } }));"),

        // The exception that leaves is one of the host here, so only a handler that may take it is concerned.
        new("error of a function of the host", "record(outcomeOf(() => failsInFunction(act)));"),
        new("error of a HostFunction", "record(outcomeOf(() => failsInHostFunction(act)));"),
        new("error of an operator", "record(outcomeOf(() => operand(act) + operand(act)));"),
        new("error of the trap get", "const p = proxy(function () { }, act); record(outcomeOf(() => { p.a; }));"),
        new("error of the trap set", "const p = proxy(function () { }, act); record(outcomeOf(() => { p.a = 1; }));"),
        new("error of the trap has", "const p = proxy(function () { }, act); record(outcomeOf(() => { 'a' in p; }));"),
        new("error of the trap deleteProperty", "const p = proxy(function () { }, act); record(outcomeOf(() => { delete p.a; }));"),
        new("error of the trap getOwnPropertyDescriptor", "const p = proxy(function () { }, act); record(outcomeOf(() => { Object.getOwnPropertyDescriptor(p, 'a'); }));"),
        new("error of the trap defineProperty", "const p = proxy(function () { }, act); record(outcomeOf(() => { Reflect.defineProperty(p, 'a', {}); }));"),
        new("error of the trap ownKeys", "const p = proxy(function () { }, act); record(outcomeOf(() => { Reflect.ownKeys(p); }));"),
        new("error of the trap apply", "const p = proxy(function () { }, act); record(outcomeOf(() => { p(); }));"),
        new("error of the trap construct", "const p = proxy(function () { }, act); record(outcomeOf(() => { new p(); }));"),
        new("error of the trap getPrototypeOf", "const p = proxy(function () { }, act); record(outcomeOf(() => { Object.getPrototypeOf(p); }));"),
        new("error of the trap setPrototypeOf", "const p = proxy(function () { }, act); record(outcomeOf(() => { Reflect.setPrototypeOf(p, null); }));"),
        new("error of the trap isExtensible", "const p = proxy(function () { }, act); record(outcomeOf(() => { Object.isExtensible(p); }));"),
        new("error of the trap preventExtensions", "const p = proxy(function () { }, act); record(outcomeOf(() => { Reflect.preventExtensions(p); }));"),
    ];

    private static string Caught(string expression)
        => $"try {{ {expression}; }} catch (e) {{ record('caught ' + e); }} finally {{ record('finally'); }}";

    /// <summary>How the clean-up of the host function throws, in a way that script can catch.</summary>
    public enum CleanUp
    {
        WithAnErrorOfScript,
        WithAnExceptionThatScriptMayCatch,
    }

    [Test]
    public void NothingIsInterrupted([ValueSource(nameof(_shapes))] Shape shape, [Values] bool scriptCatches, [Values] CleanUp cleanUp)
    {
        var expected = Run(shape, scriptCatches, cleanUp, interrupted: false);
        expected.Should().HaveCountGreaterThan(1, "the script shows how a promise ends");

        Run(shape, scriptCatches, cleanUp, interrupted: true).Should().Equal(expected);
    }

    private static List<string> Run(Shape shape, bool scriptCatches, CleanUp cleanUp, bool interrupted)
    {
        var log = new List<string>();
        var engine = InterruptibleEngine.Create(Interruption.HostException, options =>
        {
            options.Interop.AllowWrite = true;
            options.Interop.AllowOperatorOverloading = true;
            if (cleanUp == CleanUp.WithAnExceptionThatScriptMayCatch)
            {
                options.CatchClrExceptions();
            }

#if NET8_0_OR_GREATER
            options.UseWebApis();
#endif
        });
        if (cleanUp == CleanUp.WithAnExceptionThatScriptMayCatch)
        {
            // One of the few that script cannot catch even then.
            engine.SetValue("interrupt", new Action(static () => throw new ExecutionCanceledException()));
        }

        engine.Tasks.PromiseRejectionTracker += (_, args) => log.Add($"{args.Operation} {args.Value}");
        engine.SetValue("record", new Action<string>(log.Add));
        engine.SetValue("cleansUp", new ClrFunction(engine, "cleansUp", (_, arguments) =>
        {
            try
            {
                return engine.Call(arguments[0]);
            }
            finally
            {
                throw cleanUp == CleanUp.WithAnErrorOfScript
                    ? new JavaScriptException(engine.Intrinsics.Error, "clean-up failed")
                    : new IOException("clean-up failed");
            }
        }));
        // Not by its name, which another realm does not have.
        JsValue act = JsValue.Undefined;
        engine.SetValue("actsAfter", new ClrFunction(engine, "actsAfter", (_, arguments) =>
        {
            try
            {
                return engine.Call(arguments[0]);
            }
            finally
            {
                engine.Call(act);
            }
        }));
        engine.SetValue("runs", new Action<Action, Action>(RunBoth));
        engine.SetValue("runsOne", new Action<Action>(run => RunBoth(run, () => engine.Invoke("act"))));
        engine.SetValue("runsThree", new Action<Action, Action, int>(static (run, act, _) => RunBoth(run, act)));
        engine.SetValue("members", new Func<Action, Action, Members>(static (run, act) => new Members(run, act)));
        engine.SetValue("bag", new Func<Action, Action, Bag>(static (run, act) => new Bag(run, act)));
        engine.SetValue("Made", typeof(Made));
        engine.SetValue("failsInStep", new Func<Action, IEnumerable<int>>(FailsInStep));
        engine.SetValue("failsToConvert", new Func<JsValue, Action, IEnumerable<int>>(FailsToConvert));
        engine.SetValue("failsInFunction", new ClrFunction(engine, "failsInFunction", (_, arguments) => Fail<JsValue>(() => engine.Call(arguments[0]))));
        engine.SetValue("failsInHostFunction", new FailingFunction(engine));
        engine.SetValue("operand", new Func<Action, Operand>(static act => new Operand(act)));
        engine.SetValue("proxy", new ClrFunction(engine, "proxy", (_, arguments) =>
        {
            // The array belongs to this call, and the traps run after it.
            var cleanUpOfTrap = arguments[1];
            return engine.Advanced.CreateProxy(arguments[0].AsObject(), new FailingTraps(() => engine.Call(cleanUpOfTrap)));
        }));
        engine.SetValue("failsInDispose", new Func<Action, IEnumerable<int>>(FailsInDispose));
        // While the host waits for it, the engine runs what it has left to run. On a slow computer it can end before the wait
        // begins: then the test cannot see such a job, but it does not fail either.
        engine.SetValue("later", new Func<Task>(static () => Task.Delay(30)));
        engine.SetValue("waitFor", new Action<JsValue>(static promise => promise.UnwrapIfPromise()));
        engine.SetValue("numbers", new ActsWhenDisposed(() => engine.Invoke("act")));
        engine.SetValue("fails", new Action(static () => throw new InvalidOperationException("of return")));
        engine.SetValue("outcomeOf", new Func<JsValue, string>(function =>
        {
            try
            {
                engine.Call(function);
                return "no exception";
            }
            catch (Exception e)
            {
                return e.GetType().Name + ": " + e.Message;
            }
        }));
        engine.Execute($$"""
            state.passes = {{(interrupted ? "false" : "true")}};
            function act() { state.acted = true; {{(scriptCatches ? "try { cleansUp(stop); } catch { }" : "cleansUp(stop);")}} }
            function actAndThrow() { act(); throw new Error('of the script'); }
            const failing = {
                [Symbol.iterator]() { return this; },
                next() { return { done: false, value: {} }; },
                return() { fails(); },
            };
            function acts() {
                return Object.defineProperty(Promise.resolve(5), 'constructor', { get() { act(); return Promise; } });
            }
            function show(promise) {
                promise.then(
                    x => record('fulfilled ' + JSON.stringify(x)),
                    e => record('rejected ' + (e.error ? e.error + ' over ' + e.suppressed : e)));
            }

            const o = {};
            const resource = { [Symbol.dispose]() { record('disposed'); } };
            function throws() { throw new Error('of the script'); }
            const throwsThere = actsAfter.bind(null, throws);
            function getter(name, object = {}) {
                return Object.defineProperty(object, name, { configurable: true, enumerable: true, get: throwsThere });
            }
            function poisoned() { return getter('constructor', Promise.resolve(5)); }
            const steps = { [Symbol.iterator]() { return this; }, next() { return { done: false, value: 1 }; } };
            const asyncHelpers = AsyncIterator.prototype;
            const asyncSteps = {
                next() { return { done: false, value: 1 }; },
                return() { record('closed'); return {}; },
            };
            function closing(close, value = 1) {
                return {
                    [Symbol.iterator]() { return this; },
                    next() { return { done: false, value }; },
                    return() { close(); return {}; },
                };
            }
            function leave(generator) {
                const g = generator();
                g.next();
                try { record(JSON.stringify(g.return(5))); } catch (e) { record('thrown ' + e); }
                record(JSON.stringify(g.next()));
            }
            """);
        act = engine.GetValue("act");
        engine.Modules.Add("acts", "act(); export const value = 5;");
        engine.Modules.Add("awaitsAndActs", "await null; act(); export const value = 5;");
        engine.Modules.Add("actsAndAwaits", "act(); await null; export const value = 5;");
        engine.Modules.Add("awaits", "await null;");
        engine.Modules.Add("waits", "import 'awaits'; act(); export const value = 5;");
        engine.Modules.Add("waitsToo", "import 'awaits'; record('waitsToo'); export const value = 6;");
        engine.Modules.Add("disposes", "await using r = { [Symbol.asyncDispose]() { act(); } }; export const value = 5;");
        engine.Modules.Add("throwsThroughHost", "export const value = actsAfter(() => { throw new Error('of the script'); });");
        engine.Modules.Add("awaitsAndThrowsThroughHost", "await null; export const value = actsAfter(() => { throw new Error('of the script'); });");

        engine.Execute(shape.Script);
        engine.Evaluate("(async () => { await null; return 'works'; })()").UnwrapIfPromise().AsString().Should().Be("works");
        engine.Evaluate("state.acted === true").AsBoolean().Should().BeTrue("without the clean-up the shape shows nothing");
        engine.Execute("record('later call');");
        return log;
    }

    private static void RunBoth(Action run, Action act)
    {
        try
        {
            run();
        }
        finally
        {
            act();
        }
    }

    private static IEnumerable<int> FailsInStep(Action act)
    {
        Fail<int>(act);
        yield return 1;
    }

    private static IEnumerable<int> FailsToConvert(JsValue symbol, Action act)
    {
        RunBoth(() => TypeConverter.ToNumber(symbol), act);
        yield return 1;
    }

    private static IEnumerable<int> FailsInDispose(Action act)
    {
        try
        {
            yield return 1;
        }
        finally
        {
            Fail<int>(act);
        }
    }

    /// <summary>What the host does everywhere below: it fails, and then cleans up.</summary>
    private static T Fail<T>(Action act)
    {
        RunBoth(static () => throw new IOException("of the host"), act);
        return default!;
    }

    private sealed class FailingFunction(Engine engine) : HostFunction(engine, "failsInHostFunction", 1)
    {
        protected override JsValue Invoke(JsValue thisObject, JsValue[] arguments)
            => Fail<JsValue>(() => Engine.Call(arguments[0]));
    }

    public sealed class Operand(Action act)
    {
        public static int operator +(Operand left, Operand right) => left.Fails();

        private int Fails() => Fail<int>(act);
    }

    private sealed class FailingTraps(Action act) : ProxyHandler
    {
        public override JsValue? Get(ObjectInstance target, JsValue property, JsValue receiver) => Fail<JsValue?>(act);

        public override bool? Set(ObjectInstance target, JsValue property, JsValue value, JsValue receiver) => Fail<bool?>(act);

        public override bool? Has(ObjectInstance target, JsValue property) => Fail<bool?>(act);

        public override bool? DeleteProperty(ObjectInstance target, JsValue property) => Fail<bool?>(act);

        public override PropertyDescriptor? GetOwnPropertyDescriptor(ObjectInstance target, JsValue property) => Fail<PropertyDescriptor?>(act);

        public override bool? DefineProperty(ObjectInstance target, JsValue property, PropertyDescriptor descriptor) => Fail<bool?>(act);

        public override IReadOnlyList<JsValue>? OwnKeys(ObjectInstance target) => Fail<IReadOnlyList<JsValue>?>(act);

        public override JsValue? Apply(ObjectInstance target, JsValue thisObject, JsValue[] arguments) => Fail<JsValue?>(act);

        public override ObjectInstance? Construct(ObjectInstance target, JsValue[] arguments, JsValue newTarget) => Fail<ObjectInstance?>(act);

        public override JsValue? GetPrototypeOf(ObjectInstance target) => Fail<JsValue?>(act);

        public override bool? SetPrototypeOf(ObjectInstance target, JsValue prototype) => Fail<bool?>(act);

        public override bool? IsExtensible(ObjectInstance target) => Fail<bool?>(act);

        public override bool? PreventExtensions(ObjectInstance target) => Fail<bool?>(act);
    }

    public sealed class Members(Action run, Action act)
    {
        public int Value
        {
            get
            {
                RunBoth(run, act);
                return 1;
            }
            set => RunBoth(run, act);
        }

        public DayOfWeek Day
        {
            get
            {
                RunBoth(run, act);
                return DayOfWeek.Monday;
            }
        }

        public void Method() => RunBoth(run, act);

        public void Generic<T>(T value) => RunBoth(run, act);

        public void Optional(int value = 1) => RunBoth(run, act);
    }

    public sealed class Bag(Action run, Action act)
    {
        public int this[string key]
        {
            get
            {
                RunBoth(run, act);
                return 1;
            }
            set => RunBoth(run, act);
        }
    }

    public sealed class Made
    {
        public Made(Action run, Action act) => RunBoth(run, act);
    }

    private sealed class ActsWhenDisposed(Action act) : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator()
        {
            try
            {
                yield return 1;
                yield return 2;
            }
            finally
            {
                act();
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
