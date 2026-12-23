#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A conversion with no engine at hand, <c>ToNumber</c> of a symbol for one, raises an internal exception that only a
/// statement turned into a JavaScript error. A built-in that has to make something of the error itself, because its
/// specification says IfAbruptRejectPromise or the like, let that exception past, and when the thrower was a built-in
/// too no statement was in between: <c>import()</c> threw where it must return a rejected promise
/// (sebastienros/jint#4986), and an error out of a promise job ended the run.
/// <para>
/// Every row was run on Node 26, and the async iterator helpers there with core-js 3.51, with the outcome it expects
/// here. The rows Node cannot run say so, and take theirs from the specification.
/// </para>
/// <para>
/// Three cases have no row, because this branch does not report an ordinary error of a script there either: a promise that
/// an async dispose method returns and whose <c>constructor</c> throws, in an async function or an
/// <c>AsyncDisposableStack</c>, and a source's <c>return</c> that throws as <c>take</c> reaches its limit or <c>some</c>
/// has its answer.
/// </para>
/// </summary>
public class EngineLessErrorTests
{
    internal const string Harness = """
        // Built-ins that throw without an engine at hand, and without a script function to convert the error.
        const boom = isNaN.bind(null, Symbol());
        const boomSyntax = BigInt.asIntN.bind(null, 8, 'x');
        const boomGetter = (key, target = {}) => Object.defineProperty(target, key, { get: boom, enumerable: true, configurable: true });
        const boomPromise = () => boomGetter('constructor', Promise.resolve());

        // A built-in that answers `values` in turn, and throws once they have run out.
        const boomAfter = (...values) => {
            let i = 0;
            return Array.prototype.at.bind(values, { valueOf: () => i < values.length ? i++ : Symbol() });
        };
        const asyncIterable = (iterator) => ({ [Symbol.asyncIterator]: () => iterator });
        const iterable = (iterator) => ({ [Symbol.iterator]: () => iterator });
        const step = (value) => ({ value, done: false });
        const describe = (e) => e instanceof SuppressedError
            ? `Suppressed(${describe(e.error)}, ${describe(e.suppressed)})`
            : e instanceof Error ? e.constructor.name : String(e);

        let outcome = 'pending';
        const settle = (start) => {
            let promise;
            try {
                promise = start();
            } catch (e) {
                outcome = 'thrown ' + describe(e);
                return;
            }
            promise.then(v => outcome = 'fulfilled ' + String(v), e => outcome = 'rejected ' + describe(e));
        };
        """;

    private const string RejectedTypeError = "rejected TypeError";

    private static readonly (string Script, string Expected)[] LanguageRows =
    [
        // https://tc39.es/ecma262/#sec-evaluate-import-call
        ("import('./x.js', { with: new Proxy({}, { ownKeys() { return [{}]; } }) })", RejectedTypeError),
        ("import(Symbol())", RejectedTypeError),
        ("import({ toString: boom })", RejectedTypeError),
        ("import({ [Symbol.toPrimitive]: boomSyntax })", "rejected SyntaxError"),
        ("import('./x.js', boomGetter('with'))", RejectedTypeError),
        ("import('./x.js', { with: boomGetter('type') })", RejectedTypeError),
        ("import('./x.js', { with: new Proxy({}, { ownKeys: boom }) })", RejectedTypeError),
        ("(async () => { let p; try { p = import(await Symbol()); } catch { return 'thrown'; } return p; })()", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-asyncblockstart: a concise body and the parameters are no statements.
        ("(async (x) => +x)(Symbol())", RejectedTypeError),
        ("(async (x) => (await null, +x))(Symbol())", RejectedTypeError),
        ("(async (x) => BigInt(x) + (await 1n))('x')", "rejected SyntaxError"),
        ("(async (x = +Symbol()) => x)()", RejectedTypeError),
        ("(async function (x = +Symbol()) { return x; })()", RejectedTypeError),
        ("({ async m({ x = +Symbol() }) { return x; } }).m({})", RejectedTypeError),
    ];

    private static readonly (string Script, string Expected)[] PromiseRows =
    [
        // https://tc39.es/ecma262/#sec-promise-executor
        ("new Promise(boom)", RejectedTypeError),
        ("new Promise(boomSyntax)", "rejected SyntaxError"),
        ("new Promise(String.prototype.concat.bind('', Symbol()))", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-newpromisereactionjob
        ("Promise.resolve().then(boom)", RejectedTypeError),
        ("Promise.resolve().then(boomSyntax)", "rejected SyntaxError"),
        ("Promise.reject().catch(boom)", RejectedTypeError),
        ("Promise.resolve().finally(boom)", RejectedTypeError),
        ("Promise.resolve(Symbol()).then(String.prototype.concat.bind(''))", RejectedTypeError),
        ("Promise.resolve(Symbol()).then(Math.abs)", RejectedTypeError),
        ("Promise.resolve(Symbol()).then(BigInt)", RejectedTypeError),
        ("Promise.resolve('zz').then(BigInt)", "rejected SyntaxError"),

        // https://tc39.es/ecma262/#sec-promise-resolve-functions and https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob
        ("Promise.resolve(boomGetter('then'))", RejectedTypeError),
        ("Promise.resolve({ then: boom })", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-promise.try
        ("Promise.try(boom)", RejectedTypeError),
        ("Promise.try(String.prototype.concat.bind(''), Symbol())", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-promise.all and the three beside it: GetPromiseResolve, GetIterator, the
        // iterator's step, and the call of promiseResolve, whose failure closes the iterator.
        ("Promise.all.call(boomGetter('resolve', class extends Promise {}), [])", RejectedTypeError),
        ("Promise.all({ [Symbol.iterator]: boom })", RejectedTypeError),
        ("Promise.all(iterable({ next: boom }))", RejectedTypeError),
        ("Promise.allSettled(iterable({ next: boom }))", RejectedTypeError),
        ("Promise.any(iterable({ next: boom }))", RejectedTypeError),
        ("Promise.race(iterable({ next: boom }))", RejectedTypeError),
        ("Promise.all.call(class extends Promise { static resolve = boom; }, [1])", RejectedTypeError),
        ("Promise.allSettled.call(class extends Promise { static resolve = boom; }, [1])", RejectedTypeError),
        ("Promise.any.call(class extends Promise { static resolve = boom; }, [1])", RejectedTypeError),
        ("Promise.race.call(class extends Promise { static resolve = boom; }, [1])", RejectedTypeError),
        ("(() => { let closed = 0; const it = { next: () => step(1), return() { closed++; return {}; } }; return Promise.all.call(class extends Promise { static resolve = boom; }, iterable(it)).catch(e => { throw describe(e) + ' closed ' + closed; }); })()", "rejected TypeError closed 1"),
        ("(() => { let closed = 0; const it = { next: boom, return() { closed++; return {}; } }; return Promise.any(iterable(it)).catch(e => { throw describe(e) + ' closed ' + closed; }); })()", "rejected TypeError closed 0"),
    ];

    private static readonly (string Script, string Expected)[] AsyncIterationRows =
    [
        // https://tc39.es/ecma262/#sec-array.fromasync
        ("Array.fromAsync(asyncIterable({ next: boom }))", RejectedTypeError),
        ("Array.fromAsync(asyncIterable({ next: boomAfter(step(1)) }))", RejectedTypeError),
        ("Array.fromAsync(asyncIterable({ next: () => boomGetter('done') }))", RejectedTypeError),
        ("Array.fromAsync.call(function () { return boomSetter('length'); }, asyncIterable({ next: () => ({ done: true }) }))", RejectedTypeError),
        ("Array.fromAsync.call(function () { return new Proxy({}, { defineProperty: boom }); }, asyncIterable({ next: () => step(1) }))", RejectedTypeError),
        ("Array.fromAsync(asyncIterable({ next: () => step(1) }), boom)", RejectedTypeError),
        ("Array.fromAsync(asyncIterable({ next: () => step(1) }), boomPromise)", RejectedTypeError),
        ("Array.fromAsync.call(function () { return new Proxy({}, { defineProperty: boom }); }, asyncIterable({ next: () => step(1) }), x => x)", RejectedTypeError),
        ("(() => { let closed = 0; const it = { next: () => step(1), return() { closed++; return {}; } }; return Array.fromAsync(asyncIterable(it), boom).catch(e => { throw describe(e) + ' closed ' + closed; }); })()", "rejected TypeError closed 1"),
        ("Array.fromAsync({ length: Symbol() })", RejectedTypeError),
        ("Array.fromAsync(boomGetter(0, { length: 1 }))", RejectedTypeError),
        ("Array.fromAsync(boomGetter(1, { length: 2 }))", RejectedTypeError),
        ("Array.fromAsync({ length: 1 }, boom)", RejectedTypeError),
        ("Array.fromAsync.call(function () { return boomSetter('length'); }, { length: 1 })", RejectedTypeError),
        ("Array.fromAsync.call(function () { return boomSetter('length'); }, { length: 0 })", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-asyncgenerator-prototype-return: the Await of the value reads a promise's constructor.
        ("(async function* () { yield 1; })().return(boomPromise())", RejectedTypeError),
        ("(() => { const g = (async function* () { yield 1; })(); g.next(); return g.return(boomPromise()); })()", RejectedTypeError),
        ("(() => { const g = (async function* () { try { yield 1; } catch (e) { yield 'caught ' + describe(e); } })(); g.next(); return g.return(boomPromise()).then(r => r.value); })()", "fulfilled caught TypeError"),
        ("(() => { const g = (async function* () { })(); g.next(); return g.return(boomPromise()); })()", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation, yield*
        ("(async function* () { yield* asyncIterable({ next: () => boomGetter('done') }); })().next()", RejectedTypeError),
        ("(async function* () { try { yield* asyncIterable({ next: () => boomGetter('value', { done: true }) }); } catch (e) { yield 'caught ' + describe(e); } })().next().then(r => r.value)", "fulfilled caught TypeError"),

        // https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%.throw, which yield* over a sync iterable reaches.
        ("(() => { const g = (async function* () { yield* iterable({ next: () => step(1), throw: boom }); })(); return g.next().then(() => g.throw('x')); })()", RejectedTypeError),
        ("(() => { const g = (async function* () { yield* iterable(boomGetter('throw', { next: () => step(1) })); })(); return g.next().then(() => g.throw('x')); })()", RejectedTypeError),
        ("(() => { const g = (async function* () { yield* iterable({ next: () => step(1), return: boomSyntax }); })(); return g.next().then(() => g.throw('x')); })()", "rejected SyntaxError"),

        // https://tc39.es/ecma262/#sec-asynciteratorclose: under a throw completion the loop's own error wins.
        ("(async () => { for await (const x of asyncIterable({ next: () => step(1), return: () => boomPromise() })) { throw 'mine'; } })()", "rejected mine"),
        ("(async () => { for await (const x of asyncIterable({ next: () => step(1), return: boom })) { throw 'mine'; } })()", "rejected mine"),
        ("(async () => { for await (const x of asyncIterable({ next: () => step(1), return: () => boomPromise() })) { break; } })()", RejectedTypeError),

        // https://tc39.es/ecma262/#sec-%asynciteratorprototype%-%symbol.asyncdispose%
        ("asyncIteratorPrototype[Symbol.asyncDispose].call(boomGetter('return'))", RejectedTypeError),
        ("asyncIteratorPrototype[Symbol.asyncDispose].call({ return: boom })", RejectedTypeError),
        ("asyncIteratorPrototype[Symbol.asyncDispose].call({ return: () => boomPromise() })", RejectedTypeError),
    ];

    private static readonly (string Script, string Expected)[] DisposalRows =
    [
        // https://tc39.es/ecma262/#sec-disposeresources: what a dispose method throws suppresses the completion before
        // it, and the resources before it are still disposed.
        ("(async () => { using x = { [Symbol.dispose]: boom }; throw 'mine'; })()", "rejected Suppressed(TypeError, mine)"),
        ("(async () => { let log = ''; try { using a = { [Symbol.dispose]() { log += 'a'; } }; using b = { [Symbol.dispose]: boom }; } catch (e) { log += describe(e); } return log; })()", "fulfilled aTypeError"),
        ("(async () => { let log = ''; const s = new DisposableStack(); s.defer(() => { log += 'a'; }); s.defer(boom); try { s.dispose(); } catch (e) { log += describe(e); } return log; })()", "fulfilled aTypeError"),
        ("(async () => { await using x = { [Symbol.asyncDispose]: boom }; throw 'mine'; })()", "rejected Suppressed(TypeError, mine)"),
        ("(async function* () { { await using x = { [Symbol.asyncDispose]: () => boomPromise() }; throw 'mine'; } })().next()", "rejected Suppressed(TypeError, mine)"),
        ("(async () => { await using x = { [Symbol.dispose]: boom }; throw 'mine'; })()", "rejected Suppressed(TypeError, mine)"),

        // https://tc39.es/ecma262/#sec-asyncdisposablestack.prototype.disposeAsync
        ("(() => { const s = new AsyncDisposableStack(); s.defer(boom); return s.disposeAsync(); })()", RejectedTypeError),
        ("(() => { let log = ''; const s = new AsyncDisposableStack(); s.defer(() => { log += 'a'; }); s.use({ [Symbol.dispose]: boom }); return s.disposeAsync().catch(e => log + describe(e)); })()", "fulfilled aTypeError"),
    ];

    /// <summary>
    /// Proposals Node does not ship. The rows on the helpers ran on Node with core-js's polyfill.
    /// </summary>
    private static readonly (string Script, string Expected)[] ProposalRows =
    [
        // https://tc39.es/proposal-await-dictionary/#sec-promise.allkeyed
        ("Promise.allKeyed.call(boomGetter('resolve', class extends Promise {}), {})", RejectedTypeError),
        ("Promise.allKeyed(new Proxy({}, { ownKeys() { return [{}]; } }))", RejectedTypeError),
        ("Promise.allKeyed(boomGetter('a'))", RejectedTypeError),
        ("Promise.allSettledKeyed.call(boomGetter('resolve', class extends Promise {}), {})", RejectedTypeError),
        ("Promise.allSettledKeyed(boomGetter('a'))", RejectedTypeError),
    ];

    private static readonly (string Script, string Expected)[] AsyncIteratorHelperRows =
    [
        // https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%-object, whose methods AsyncIterator.from hands out.
        ("AsyncIterator.from(iterable({ next: boom })).next()", RejectedTypeError),
        ("AsyncIterator.from(iterable({ next: () => boomGetter('done') })).next()", RejectedTypeError),
        ("AsyncIterator.from(iterable({ next: () => step(boomPromise()) })).next()", RejectedTypeError),
        ("AsyncIterator.from(iterable(boomGetter('return', { next: () => step(1) }))).return()", RejectedTypeError),
        ("AsyncIterator.from(iterable({ next: () => step(1), return: boom })).return()", RejectedTypeError),

        // https://tc39.es/proposal-async-iterator-helpers/#sec-wrapforvalidasynciteratorprototype.next
        ("AsyncIterator.from({ next: boom }).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1), return: boom }).return()", RejectedTypeError),

        // https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.map and the ones beside it
        ("AsyncIterator.from({ next: () => step(1) }).map(boom).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).map(() => boomPromise()).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).filter(boom).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).filter(() => boomPromise()).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).flatMap(boom).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).flatMap(() => boomPromise()).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).flatMap(() => ({ [Symbol.asyncIterator]: boom })).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).flatMap(() => ({ next: boom })).next()", RejectedTypeError),
        ("(() => { const it = AsyncIterator.from({ next: () => step(1) }).flatMap(() => ({ next: boomAfter(step(1)) })); return it.next().then(() => it.next()); })()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).flatMap(() => ({ next: () => boomGetter('done') })).next()", RejectedTypeError),
        ("mapOf({ next: boom }).next()", RejectedTypeError),
        ("mapOf({ next: () => boomGetter('done') }).next()", RejectedTypeError),
        ("mapOf({ next: () => boomGetter('value') }).next()", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).forEach(boom)", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).forEach(() => boomPromise())", RejectedTypeError),
        ("AsyncIterator.from({ next: () => step(1) }).reduce(boom)", RejectedTypeError),
        ("AsyncIterator.prototype.toArray.call({ next: boom })", RejectedTypeError),
        ("AsyncIterator.prototype.toArray.call({ next: () => boomGetter('done') })", RejectedTypeError),
    ];

    private const string HarnessTail = """

        const boomSetter = (key, target = {}) => Object.defineProperty(target, key, { set: boom });
        const asyncIteratorPrototype = Object.getPrototypeOf(Object.getPrototypeOf(async function* () { }.prototype));
        const mapOf = (source) => AsyncIterator.prototype.map.call(source, x => x);
        """;

    public static TheoryData<string, string> Rows()
    {
        var data = new TheoryData<string, string>();
        foreach (var (script, expected) in LanguageRows
            .Concat(PromiseRows)
            .Concat(AsyncIterationRows)
            .Concat(DisposalRows)
            .Concat(ProposalRows)
            .Concat(AsyncIteratorHelperRows))
        {
            data.Add(script, expected);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void AnErrorRaisedWithoutAnEngineSettlesWhatTheSpecificationSettlesWithIt(string script, string expected)
    {
        Settle(new Engine(), script).Should().Be(expected);
    }

    /// <summary>
    /// Three steps that run in a promise job had no handler at all, so an ordinary error of a script escaped them as well,
    /// and the promise stayed pending.
    /// </summary>
    [Theory]
    // https://tc39.es/ecma262/#sec-array.fromasync: IteratorComplete and IteratorValue leave the source open.
    // Node 26 rejects with the same errors, but closes the source.
    [InlineData("Array.fromAsync(source({ next: () => boomGetter('done') }))", "rejected TypeError closed 0")]
    [InlineData("Array.fromAsync(source({ next: () => boomGetter('value') }))", "rejected TypeError closed 0")]
    [InlineData("Array.fromAsync(source({ next: () => ({ get done() { throw 'mine'; } }) }))", "rejected mine closed 0")]
    [InlineData("Array.fromAsync(source({ next: () => ({ get value() { throw 'mine'; } }) }))", "rejected mine closed 0")]
    // The await before the mapper reads a promise's constructor, and a failed one closes the source.
    [InlineData("Array.fromAsync(source({ next: () => step(boomPromise()) }), x => x)", "rejected TypeError closed 1")]
    [InlineData("Array.fromAsync(source({ next: () => step(Object.defineProperty(Promise.resolve(), 'constructor', { get() { throw 'mine'; } })) }), x => x)", "rejected mine closed 1")]
    // https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.filter: the step after a value it dropped.
    [InlineData("filterOf(source({ next: boomAfter(step(1)) })).next()", "rejected TypeError closed 0")]
    [InlineData("filterOf(source({ next() { if (this.over) { throw 'mine'; } this.over = true; return step(1); } })).next()", "rejected mine closed 0")]
    public void AStepInAPromiseJobThatThrowsRejects(string script, string expected)
    {
        var counting = $$"""
            (() => {
                let closed = 0;
                const source = (iterator) => Object.assign(iterator, { return() { closed++; return {}; }, [Symbol.asyncIterator]() { return this; } });
                const filterOf = (iterator) => AsyncIterator.prototype.filter.call(iterator, () => false);
                return {{script}}.catch(e => { throw describe(e) + ' closed ' + closed; });
            })()
            """;

        Settle(new Engine(), counting).Should().Be(expected);
    }

    /// <summary>
    /// The return branch of an async generator's <c>yield*</c>, step 7.c of
    /// https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation: a <c>return</c> that throws
    /// ends the delegation, whatever raised the error, so a body that catches it goes on behind the <c>yield*</c>.
    /// </summary>
    [Theory]
    [InlineData("{ next: () => step(1), return: boom }")]
    [InlineData("boomGetter('return', { next: () => step(1) })")]
    [InlineData("{ next: () => step(1), return: () => boomPromise() }")]
    [InlineData("{ next: () => step(1), return() { throw new TypeError(); } }")]
    public void AFailedReturnEndsTheDelegationOfAnAsyncGenerator(string source)
    {
        var script = $$"""
            (async () => {
                const g = (async function* () {
                    try { yield* asyncIterable({{source}}); } catch (e) { yield e.name; }
                    yield 'after';
                })();
                const log = [];
                const add = (r) => log.push(`${r.value}:${r.done}`);
                add(await g.next());
                add(await g.return(1));
                add(await g.next());
                add(await g.next());
                return log.join();
            })()
            """;

        Settle(new Engine(), script).Should().Be("fulfilled 1:false,TypeError:false,after:false,undefined:true");
    }

    /// <summary>
    /// The reaction job is entered by the engine and not by a script, so what escaped it reached the host, as an
    /// exception that is not even a <see cref="JavaScriptException"/>, and the jobs behind it did not run.
    /// </summary>
    [Fact]
    public void AReactionHandlerThatThrowsDoesNotEndTheRun()
    {
        var engine = new Engine();

        engine.Evaluate("""
            var log = [];
            Promise.resolve(Symbol()).then(String.prototype.concat.bind('')).catch(e => log.push(e.constructor === TypeError, e.message));
            Promise.resolve().then(() => log.push('later job'));
            """);

        engine.Evaluate("log.join()").AsString().Should().Be("later job,true,Cannot convert a Symbol value to a string");
    }

    [Fact]
    public void AThenableJobThatThrowsDoesNotEndTheRun()
    {
        var engine = new Engine();

        engine.Evaluate("""
            var log = [];
            Promise.resolve({ then: isNaN.bind(null, Symbol()) }).catch(e => log.push(e.constructor === TypeError, e.message));
            Promise.resolve().then(() => log.push('later job'));
            """);

        engine.Evaluate("log.join()").AsString().Should().Be("later job,true,Cannot convert a Symbol value to a number");
    }

    /// <summary>
    /// <see cref="Options.HostOptions.JobCallbacks"/> gives the reaction and the thenable job a second body each.
    /// </summary>
    [Theory]
    [InlineData("Promise.resolve().then(boom)")]
    [InlineData("Promise.resolve({ then: boom })")]
    public void AJobCallbackThatThrowsRejects(string script)
    {
        var engine = new Engine(options => options.Host.JobCallbacks = new CapturingHooks());

        Settle(engine, script).Should().Be(RejectedTypeError);
    }

    /// <summary>
    /// A job runs with no script on the stack, so the realm of the error is the handler's own:
    /// https://tc39.es/ecma262/#sec-newpromisereactionjob step 3, https://tc39.es/ecma262/#sec-getfunctionrealm.
    /// </summary>
    /// <remarks>
    /// Not so for a <c>then</c> getter that throws as a job resolves its promise with the object: a promise keeps no realm
    /// here, so that error is one of the running realm, which in a job is the engine's own.
    /// </remarks>
    [Theory]
    [InlineData("Promise.resolve().then(boom)")]
    [InlineData("Promise.resolve({ then: boom })")]
    [InlineData("Promise.resolve().then(new Proxy(boom, {}))")]
    [InlineData("Promise.try(boom)")]
    [InlineData("new Promise(boom)")]
    [InlineData("import(Symbol())")]
    [InlineData("(async (x) => (await null, +x))(Symbol())")]
    [InlineData("Array.fromAsync([1], boom)")]
    [InlineData("AsyncIterator.from({ next: () => ({ value: 1 }) }).map(boom).next()")]
    public void TheErrorBelongsToTheRealmOfTheFunctionThatThrewIt(string script)
    {
        var engine = new Engine();

        engine.Execute("var shadow = new ShadowRealm();");
        engine.Evaluate($$"""
            shadow.evaluate(`
                var boom = isNaN.bind(null, Symbol());
                var outcome = 'pending';
                {{script}}.catch(e => { outcome = e.constructor === TypeError && e instanceof TypeError; });
                0`)
            """);

        engine.Evaluate("shadow.evaluate('outcome')").Should().Be(JsBoolean.True);
    }

    /// <summary>
    /// A handler whose realm cannot be told any more, a proxy that revokes itself as it is called, takes the current one:
    /// https://tc39.es/ecma262/#sec-newpromisereactionjob step 3.
    /// </summary>
    [Fact]
    public void AHandlerThatIsRevokedAsItThrowsRejects()
    {
        Settle(new Engine(), """
            (() => {
                const { proxy, revoke } = Proxy.revocable(() => { }, { get apply() { revoke(); return boom; } });
                return Promise.resolve().then(proxy);
            })()
            """).Should().Be(RejectedTypeError);
    }

    /// <summary>
    /// A function from another realm answers for every failure with a TypeError of the caller's:
    /// https://tc39.es/proposal-shadowrealm/#sec-wrapped-function-exotic-objects-call-thisargument-argumentslist.
    /// </summary>
    [Fact]
    public void AWrappedFunctionTurnsEveryErrorIntoTheCallersTypeError()
    {
        var engine = new Engine();

        engine.Evaluate("""
            const wrapped = new ShadowRealm().evaluate("BigInt.asIntN.bind(null, 8, 'x')");
            let error;
            try { wrapped(); } catch (e) { error = e; }
            error.constructor === TypeError
            """).Should().Be(JsBoolean.True);
    }

    /// <summary>
    /// What bounds the run stays what ends it: none of it is an error a script may see as a rejection.
    /// </summary>
    [Theory]
    [InlineData("import({ toString: spin })")]
    [InlineData("new Promise(spin)")]
    [InlineData("Promise.try(spin)")]
    [InlineData("Promise.resolve().then(spin)")]
    [InlineData("Promise.resolve({ then: spin })")]
    [InlineData("(async (x = spin()) => x)()")]
    [InlineData("(async () => (await null, spin()))()")]
    [InlineData("Array.fromAsync([1], spin)")]
    [InlineData("AsyncIterator.from({ next: spin }).next()")]
    [InlineData("(() => { const s = new AsyncDisposableStack(); s.defer(spin); return s.disposeAsync(); })()")]
    public void AConstraintStillEndsTheRun(string script)
    {
        var engine = new Engine(options => options.MaxStatements(1_000));
        engine.Execute("var outcome = 'pending'; const spin = () => { while (true) { } };");

        var run = () => engine.Evaluate($"{script}.then(() => outcome = 'fulfilled', () => outcome = 'rejected');");

        run.Should().Throw<StatementsCountOverflowException>();
        engine.Evaluate("outcome").AsString().Should().Be("pending");
    }

    private sealed class CapturingHooks : JobCallbackHooks
    {
        protected internal override object? Capture(Engine engine) => this;

        protected internal override object? Enter(Engine engine, object hostDefined) => null;

        protected internal override void Exit(Engine engine, object? token)
        {
        }
    }

    private static string Settle(Engine engine, string script)
    {
        engine.Execute(Harness + HarnessTail);
        engine.Execute($"settle(() => {script});");
        engine.Advanced.ProcessTasks();
        return engine.Evaluate("outcome").AsString();
    }
}
