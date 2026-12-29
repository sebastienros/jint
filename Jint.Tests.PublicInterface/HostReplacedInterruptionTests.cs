#nullable enable

using System.Collections;
using Jint.Native;
using Jint.Runtime;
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
        new("array pattern that an error closes", "record(outcomeOf(() => { const [x = actAndThrow()] = failing; }));"),
        new("built-in that an error closes", "record(outcomeOf(() => Array.from(failing, actAndThrow)));"),
    ];

    /// <summary>How the clean-up of the host function fails, in a way that script can catch.</summary>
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
            function act() { {{(scriptCatches ? "try { cleansUp(stop); } catch { }" : "cleansUp(stop);")}} }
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
            """);
        engine.Modules.Add("acts", "act(); export const value = 5;");
        engine.Modules.Add("awaitsAndActs", "await null; act(); export const value = 5;");
        engine.Modules.Add("actsAndAwaits", "act(); await null; export const value = 5;");
        engine.Modules.Add("awaits", "await null;");
        engine.Modules.Add("waits", "import 'awaits'; act(); export const value = 5;");
        engine.Modules.Add("waitsToo", "import 'awaits'; record('waitsToo'); export const value = 6;");
        engine.Modules.Add("disposes", "await using r = { [Symbol.asyncDispose]() { act(); } }; export const value = 5;");

        engine.Execute(shape.Script);
        engine.Evaluate("(async () => { await null; return 'works'; })()").UnwrapIfPromise().AsString().Should().Be("works");
        engine.Execute("record('later call');");
        return log;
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
