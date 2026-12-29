#nullable enable

using Jint.Runtime;
using Jint.Runtime.Interop;
#if NET8_0_OR_GREATER
using Microsoft.Extensions.Time.Testing;
#endif

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Pins, from an embedder's side, that what no script can catch reaches the host from an iterator's <c>return</c>, an
/// execution constraint that trips there or the exception of a host function it calls, when a throw completion is what is
/// closing the iterator.
/// </summary>
/// <remarks>
/// <para>
/// IteratorClose step 5 (https://tc39.es/ecma262/#sec-iteratorclose) lets a throw completion win over whatever
/// <c>return</c> throws, and Jint discarded everything there, the exception of a constraint included. So a time,
/// cancellation, recursion-depth or array-size bound spent inside <c>return</c> bounded nothing: a script that caught the
/// error that had closed the iterator went on and finished normally, and one that did not handed the host its own error
/// in place of the bound's. A statement limit was lost in the second shape only, since the empty <c>catch</c> block of the
/// first checks it again; a memory limit was never lost outright, being checked again on the way out of the entry too.
/// </para>
/// <para>
/// Every site below but one leaves through such a throw, from each kind of function body the interpreter runs it in, in
/// both shapes, with nothing after the close. The exception is the zip whose shortest member ran out, which closes the
/// rest with a return completion. It is here beside the strict length mismatch because a bound propagating out of a
/// zip's IteratorCloseAll once left the iterator it tripped in for the zip's own catch to close a second time, and the
/// one-call assertion every row makes is what catches that. A bounded loop stands in for the <c>for (;;) {}</c> that found this, so a build
/// where a bound never trips fails rather than hangs, and the clock and the token are moved from inside <c>return</c> so
/// no row depends on how fast it runs. What a script could catch is still discarded, which the control rows pin over the
/// same sites.
/// </para>
/// <para>
/// The exception of a host function was discarded for longer than the bounds, so the host never saw a failure of its
/// own code. It is no throw completion either, so it has the same rows ("HostException").
/// </para>
/// </remarks>
public class HostIteratorCloseConstraintTests
{
    /// <summary>
    /// What every row shares: iterables whose <c>return</c> reports that it was reached and then runs the row's
    /// <c>trip</c>, and a <c>fail</c> that is the throw closing them.
    /// </summary>
    private const string Prelude = """
        function fail() { throw new Error('body'); }
        function makeIterator(produce) {
            return {
                next() { return { value: produce(), done: false }; },
                return() { reached(); trip(); return {}; },
            };
        }
        function makeIterable(produce) { return { [Symbol.iterator]() { return makeIterator(produce); } }; }
        const iterable = makeIterable(() => undefined);
        const entries = makeIterable(() => ({}));
        const finished = { [Symbol.iterator]() { return { next() { return { value: undefined, done: true }; } }; } };
        const asyncIterable = {
            [Symbol.asyncIterator]() {
                return {
                    next() { return Promise.resolve({ value: undefined, done: false }); },
                    return() { reached(); trip(); return Promise.resolve({}); },
                };
            },
        };
        const helpers = AsyncIterator.prototype;
        function asyncIterator() { return asyncIterable[Symbol.asyncIterator](); }
        function poisonedPromise() {
            const promise = Promise.resolve(1);
            Object.defineProperty(promise, 'constructor', { get: fail });
            return promise;
        }
        function rejectingDisposable() {
            return { [Symbol.asyncDispose]() { return Promise.reject(new Error('body')); } };
        }
        function spin() { for (let i = 0; i < 100000; i++) { } }
        function deep(n) { return n === 0 ? 0 : 1 + deep(n - 1); }
        var caught = 'nothing was caught';

        """;

    /// <summary>
    /// A close, as a statement list, and what a control row's <c>catch</c> sees from it: <c>fail</c>'s error for every
    /// close a throw performs, the <c>TypeError</c> for the one a strict zip throws itself, and nothing for the one close
    /// here that no throw performs, which therefore has no control row.
    /// </summary>
    private sealed record Site(string Statements, string? Caught = "body");

    /// <summary>Each close an iterator gets on the way out of a throw, plus one zip close that no throw performs.</summary>
    private static readonly Dictionary<string, Site> SyncSites = new(StringComparer.Ordinal)
    {
        ["for-of with a throwing body"] = new("for (const x of iterable) { fail(); }"),
        ["array destructuring"] = new("const [a = fail()] = iterable;"),
        ["parameter destructuring"] = new("(function ([a = fail()]) { })(iterable);"),
        ["yield* closed by its consumer"] = new("function* g() { yield* iterable; } for (const x of g()) { fail(); }"),
        ["Array.from"] = new("Array.from(iterable, fail);"),
        ["Map constructor"] = new("class M extends Map { set() { fail(); } } new M(entries);"),
        ["Set constructor"] = new("class S extends Set { add() { fail(); } } new S(iterable);"),
        ["WeakSet constructor"] = new("class W extends WeakSet { add() { fail(); } } new W(entries);"),
        ["Object.fromEntries"] = new("Object.fromEntries(makeIterable(() => ({ get 0() { return fail(); } })));"),
        ["Iterator.prototype.forEach"] = new("Iterator.from(iterable).forEach(fail);"),
        ["Iterator.prototype.take argument"] = new("Iterator.prototype.take.call(makeIterator(() => undefined), { valueOf: fail });"),
        ["AsyncIterator.prototype.take argument"] = new("AsyncIterator.prototype.take.call(makeIterator(() => undefined), { valueOf: fail });"),
        ["iterator helper step"] = new("Iterator.from(iterable).map(fail).next();"),
        ["Iterator.zip argument"] = new("Iterator.zip([iterable, { get [Symbol.iterator]() { return fail(); } }]);"),
        ["Iterator.zipKeyed argument"] = new("Iterator.zipKeyed({ a: iterable, get b() { return fail(); } });"),
        ["Iterator.zip step"] = new("Iterator.zip([iterable, { [Symbol.iterator]() { return { next: fail }; } }]).next();"),
        ["Iterator.zip strict length mismatch"] = new("Iterator.zip([iterable, finished], { mode: 'strict' }).next();", "TypeError"),
        // IteratorCloseAll with a return completion: the shortest member ran out, and no throw is leaving.
        ["Iterator.zip shortest exhaustion"] = new("Iterator.zip([finished, iterable]).next();", Caught: null),
    };

    /// <summary>The closes only an async function or an async generator can reach.</summary>
    private static readonly Dictionary<string, Site> AsyncSites = new(StringComparer.Ordinal)
    {
        ["for await over an async iterable"] = new("for await (const x of asyncIterable) { fail(); }"),
        ["for await over a sync iterable"] = new("for await (const x of iterable) { fail(); }"),
        ["for await over a rejected value"] = new("for await (const x of makeIterable(() => Promise.reject(new Error('body')))) { }"),
        ["for await over a value whose constructor throws"] = new("for await (const x of makeIterable(poisonedPromise)) { }"),
        ["for-of whose await using dispose rejects"] = new("for (await using x of makeIterable(rejectingDisposable)) { }"),
        ["Promise.all"] = new("class P extends Promise { static resolve() { fail(); } } await P.all(iterable);"),
        ["Promise.allSettled"] = new("class P extends Promise { static resolve() { fail(); } } await P.allSettled(iterable);"),
        ["Promise.any"] = new("class P extends Promise { static resolve() { fail(); } } await P.any(iterable);"),
        ["Promise.race"] = new("class P extends Promise { static resolve() { fail(); } } await P.race(iterable);"),
        ["Array.fromAsync"] = new("await Array.fromAsync(asyncIterable, fail);"),
        ["Array.fromAsync, answer of the mapper"] = new("await Array.fromAsync(asyncIterable, poisonedPromise);"),
        ["Array.fromAsync, storing a value"] = new("await Array.fromAsync.call(function () { return new Proxy({}, { defineProperty: fail }); }, asyncIterable);"),
        ["Array.fromAsync, storing a mapped value"] = new("await Array.fromAsync.call(function () { return new Proxy({}, { defineProperty: fail }); }, asyncIterable, x => x);"),
        ["AsyncIterator.prototype.map"] = new("await helpers.map.call(asyncIterator(), fail).next();"),
        ["AsyncIterator.prototype.filter"] = new("await helpers.filter.call(asyncIterator(), fail).next();"),
        ["AsyncIterator.prototype.flatMap"] = new("await helpers.flatMap.call(asyncIterator(), fail).next();"),
        ["AsyncIterator.prototype.flatMap, opening the inner iterator"] = new("await helpers.flatMap.call(asyncIterator(), () => ({ get [Symbol.asyncIterator]() { return fail(); } })).next();"),
        ["AsyncIterator.prototype.flatMap, step of the inner iterator"] = new("await helpers.flatMap.call(asyncIterator(), () => ({ next() { return fail(); } })).next();"),
        ["AsyncIterator.prototype.flatMap, result of the inner iterator"] = new("await helpers.flatMap.call(asyncIterator(), () => ({ next() { return { get done() { return fail(); } }; } })).next();"),
        ["AsyncIterator.prototype.reduce"] = new("await helpers.reduce.call(asyncIterator(), fail, 0);"),
        ["AsyncIterator.prototype.reduce, answer of the reducer"] = new("await helpers.reduce.call(asyncIterator(), poisonedPromise, 0);"),
        ["AsyncIterator.prototype.forEach"] = new("await helpers.forEach.call(asyncIterator(), fail);"),
        ["AsyncIterator.prototype.forEach, answer of the callback"] = new("await helpers.forEach.call(asyncIterator(), poisonedPromise);"),
        ["AsyncIterator.prototype.some"] = new("await helpers.some.call(asyncIterator(), fail);"),
        ["AsyncIterator.prototype.every"] = new("await helpers.every.call(asyncIterator(), fail);"),
        ["AsyncIterator.prototype.find"] = new("await helpers.find.call(asyncIterator(), fail);"),
    };

    /// <summary>The bodies a site runs in: the script itself, and each kind of function that suspends.</summary>
    private static readonly Dictionary<string, string> Contexts = new(StringComparer.Ordinal)
    {
        ["script"] = "/*BODY*/",
        ["generator"] = "(function* () { /*BODY*/ })().next();",
        ["async function"] = "(async () => { /*BODY*/ })();",
        ["async generator"] = "(async function* () { /*BODY*/ })().next();",
    };

    private static readonly string[] SyncContexts = ["script", "generator", "async function"];

    private static readonly string[] AsyncContexts = ["async function", "async generator"];

    /// <summary>
    /// The bounds, each tripped from inside <c>return</c> by the row's <c>trip</c>, and the exception of a host function
    /// that <c>trip</c> calls.
    /// </summary>
    private static readonly string[] Bounds =
    [
        "LimitStatements",
        "ObserveCancellation",
        "MaxRecursionDepth",
        "MaxArraySize",
        "HostException",
#if NET8_0_OR_GREATER
        // A host clock the row moves, and a per-thread allocation counter .NET Framework does not have.
        "LimitExecutionTime",
        "LimitMemory",
#endif
    ];

    /// <summary>
    /// What a script can catch, thrown from inside <c>return</c>: a <c>throw</c>, and the <c>RangeError</c> the stack
    /// overflow guard raises for a recursion nothing else bounds.
    /// </summary>
    private static readonly string[] Controls = ["throw", "StackOverflowGuard"];

    private static IEnumerable<(string Site, string Context)> Placements()
    {
        foreach (var site in SyncSites.Keys)
        {
            foreach (var context in SyncContexts)
            {
                yield return (site, context);
            }
        }

        foreach (var site in AsyncSites.Keys)
        {
            foreach (var context in AsyncContexts)
            {
                yield return (site, context);
            }
        }
    }

    public static TestCases<string, string, string> ConstraintRows()
    {
        var rows = new TestCases<string, string, string>();
        foreach (var bound in Bounds)
        {
            foreach (var (site, context) in Placements())
            {
                rows.Add(bound, site, context);
            }
        }

        return rows;
    }

    public static TestCases<string, string, string> ControlRows()
    {
        var rows = new TestCases<string, string, string>();
        foreach (var control in Controls)
        {
            foreach (var (site, context) in Placements())
            {
                if (SiteOf(site).Caught is not null)
                {
                    rows.Add(control, site, context);
                }
            }
        }

        return rows;
    }

    /// <summary>The sites that <c>fail</c> closes, with what it does instead of throwing an error of the script.</summary>
    public static TestCases<string, string, string> LeavingRows()
    {
        var rows = new TestCases<string, string, string>();
        foreach (var (site, context) in Placements())
        {
            var statements = SiteOf(site).Statements;
            if (statements.Contains("fail") || statements.Contains("poisonedPromise"))
            {
                rows.Add("stopFirst", site, context);
                rows.Add("() => deep(1000)", site, context);
            }
        }

        return rows;
    }

    public static TestCases<string> BoundRows() => new(Bounds);

    /// <summary>
    /// A script that catches the error closing the iterator, and has nothing left to run, does not finish: the bound
    /// reaches the host as its own exception, and it tripped inside <c>return</c>, which exactly one call reached.
    /// </summary>
    [TestCaseSource(nameof(ConstraintRows))]
    public void AConstraintThatTripsInsideReturnEndsACatchingScript(string bound, string site, string context)
    {
        using var harness = new Harness(bound);

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(Place(site, context, handler: ""))));

        thrown.Should().BeOfType(harness.Expected!, "a bound spent inside return() is no completion the closing throw may discard");
        harness.ReturnCalls.Should().Be(1, "the bound has to trip inside return(), not before the close reaches it");
    }

    /// <summary>
    /// A script that lets the error closing the iterator escape hands the host the bound's exception, not its own error.
    /// </summary>
    [TestCaseSource(nameof(ConstraintRows))]
    public void AConstraintThatTripsInsideReturnReachesTheHostInPlaceOfTheScriptsError(string bound, string site, string context)
    {
        using var harness = new Harness(bound);

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(Place(site, context, handler: null))));

        thrown.Should().BeOfType(harness.Expected!, "a bound spent inside return() is no completion the closing throw may discard");
        harness.ReturnCalls.Should().Be(1, "the bound has to trip inside return(), not before the close reaches it");
    }

    /// <summary>
    /// The same sites with what a script can catch thrown from <c>return</c>: discarded, and the error that closed the
    /// iterator is the one the script sees (IteratorClose step 5).
    /// </summary>
    [TestCaseSource(nameof(ControlRows))]
    public void WhatAScriptCanCatchFromReturnIsStillDiscarded(string control, string site, string context)
    {
        using var harness = new Harness(control);

        harness.Engine.Evaluate(harness.Script(
            Place(site, context, handler: "caught = e instanceof TypeError ? 'TypeError' : e && e.message;")));

        harness.Engine.Evaluate("caught").Should().Be(SiteOf(site).Caught!);
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>
    /// When what closes the iterator is itself for the host, a limit or the exception of a host function, a later host
    /// exception from <c>return</c> does not take its place: the first one says why the run ended.
    /// </summary>
    [TestCaseSource(nameof(LeavingRows))]
    public void AHostExceptionFromReturnDoesNotReplaceOneThatIsLeavingAlready(string leaving, string site, string context)
    {
        using var harness = new Harness("HostException");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            "fail = " + leaving + ";\n" + Place(site, context, handler: ""))));

        if (leaving == "stopFirst")
        {
            thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the first");
        }
        else
        {
            thrown.Should().BeOfType<RecursionDepthOverflowException>();
        }

        // What is leaving closes the iterator, whether or not a script can catch it.
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>A source that fails by itself is not closed, also when script cannot catch what it fails with.</summary>
    [TestCase("const mapped = helpers.map.call(source(), x => x); mapped.next().then(() => mapped.next());")]
    [TestCase("helpers.filter.call(source(), x => false).next();")]
    [TestCase("helpers.flatMap.call(source(), x => []).next();")]
    [TestCase("helpers.reduce.call(source(), x => x, 0);")]
    [TestCase("helpers.forEach.call(source(), x => x);")]
    [TestCase("Array.fromAsync({ [Symbol.asyncIterator]: source }, x => x);")]
    public void AnInterruptionOfTheStepOfAnAsyncSourceDoesNotCloseIt(string statements)
    {
        using var harness = new Harness("throw");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script("""
            function source() {
                let steps = 0;
                return {
                    next() { if (steps++ === 1) stopFirst(); return Promise.resolve({ value: 1, done: false }); },
                    return() { reached(); return {}; },
                };
            }

            """ + statements)));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the first");
        harness.ReturnCalls.Should().Be(0);
    }

    /// <summary>The source of <c>flatMap</c> is closed also when the <c>return</c> of the inner iterator ends in an interruption.</summary>
    [Test]
    public void AnInterruptionOfTheInnerReturnClosesTheSourceOfAnAsyncFlatMap()
    {
        using var harness = new Harness("throw");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script("""
            const flat = helpers.flatMap.call(asyncIterator(), () => ({
                next() { return { value: 1, done: false }; },
                return() { stopFirst(); },
            }));
            flat.next().then(() => flat.return());
            """)));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the first");
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>
    /// What the <c>Dispose</c> of a host enumerator raises takes the place of what closes the iterator only as what
    /// <c>return</c> raises does: a limit, unless another one is leaving. A host exception from it is dropped.
    /// </summary>
    [Test]
    public void OnlyTheFirstLimitTakesThePlaceOfWhatDisposesAnEnumerator(
        [Values(
            "for (const x of items) { fail(); }",
            "const [{ x = fail() }] = items;",
            "Array.from(items, fail);",
            "Iterator.from(items).forEach(fail);",
            "const i = items[Symbol.iterator](); i.throw = fail; const g = (function* () { yield* i; })(); g.next(); g.throw(1);",
            "(async () => { for await (const x of items) { fail(); } })();")] string statements,
        [Values("a limit", "a host exception", "an error")] string leaving,
        [Values("a limit", "a host exception")] string raised)
    {
        using var harness = new Harness("HostException");
        harness.Engine.SetValue("disposing", new Func<Action, IEnumerable<int>>(Disposing));

        var fail = leaving switch { "a limit" => "() => deep(1000)", "a host exception" => "stopFirst", _ => "() => { throw new Error('body'); }" };
        var dispose = raised == "a limit" ? "new Array(5000)" : "stop()";
        var isAsync = statements.StartsWith("(async", StringComparison.Ordinal);
        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            $"fail = {fail}; const items = disposing(() => {{ reached(); {dispose}; }}); {statements}")));

        harness.ReturnCalls.Should().Be(1);
        switch (leaving, raised)
        {
            case ("a limit", _):
                thrown.Should().BeOfType<RecursionDepthOverflowException>();
                break;
            case (_, "a limit"):
                thrown.Should().BeOfType<MemoryLimitExceededException>();
                break;
            case ("a host exception", _):
                thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the first");
                break;
            default:
                if (isAsync)
                {
                    thrown.Should().BeNull();
                }
                else
                {
                    thrown.Should().BeOfType<JavaScriptException>().Which.Message.Should().Be("body");
                }

                break;
        }
    }

    /// <summary>
    /// An exception in <c>return</c> that the clean-up of a host function replaced is not leaving: what <c>Dispose</c> raises
    /// after it is judged by what does leave.
    /// </summary>
    [TestCase("throw new Error('body')", "deep(1000)", typeof(MemoryLimitExceededException))]
    [TestCase("stopFirst()", "deep(1000)", typeof(MemoryLimitExceededException))]
    [TestCase("deep(1000)", "stop()", typeof(RecursionDepthOverflowException))]
    public void AReplacedExceptionInReturnDoesNotDecideWhatDisposeMayRaise(string leaving, string replaced, Type expected)
    {
        using var harness = new Harness("HostException");
        var engine = harness.Engine;
        engine.SetValue("disposing", new Func<Action, IEnumerable<int>>(Disposing));
        engine.SetValue("cleansUp", new ClrFunction(engine, "cleansUp", (_, arguments) =>
        {
            try
            {
                return engine.Call(arguments[0]);
            }
            finally
            {
                throw new JavaScriptException(engine.Intrinsics.Error, "clean-up failed");
            }
        }));

        var thrown = Caught.Exception(() => engine.Evaluate(harness.Script($$"""
            const items = disposing(() => { reached(); new Array(5000); });
            Object.getPrototypeOf(items[Symbol.iterator]()).return = () => {
                reached();
                try { cleansUp(() => { {{replaced}}; }); } catch { }
                return {};
            };
            for (const x of items) { {{leaving}}; }
            """)));

        thrown.Should().BeOfType(expected);
        harness.ReturnCalls.Should().Be(2);
    }

    private static IEnumerable<int> Disposing(Action dispose)
    {
        try
        {
            yield return 1;
            yield return 2;
        }
        finally
        {
            dispose();
        }
    }

    /// <summary>A limit reached in <c>return</c> does take the place of a host exception, so no limit is ever lost.</summary>
    [Test]
    public void ALimitReachedInReturnReplacesAHostException()
    {
        using var harness = new Harness("MaxRecursionDepth");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            "for (const x of iterable) { stop(); }")));

        thrown.Should().BeOfType<RecursionDepthOverflowException>();
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>A limit does not take the place of another one that is leaving, so a recursion raises only one.</summary>
    [TestCase("for (const x of iterable) { fail(); }")]
    [TestCase("const [a = fail()] = iterable;")]
    [TestCase("Array.from(iterable, fail);")]
    [TestCase("class P extends Promise { static resolve() { fail(); } } P.all(iterable);")]
    [TestCase("Iterator.zip([iterable, { [Symbol.iterator]() { return { next: fail }; } }]).next();")]
    public void ALimitReachedInReturnDoesNotReplaceAnotherLimit(string statements)
    {
        using var harness = new Harness("HostException");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            "fail = () => deep(1000); trip = () => new Array(5000); " + statements)));

        thrown.Should().BeOfType<RecursionDepthOverflowException>();
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>
    /// A host exception from the <c>return</c> of one iterator leaves none of the others open: the close goes on with them,
    /// for that exception, before the host gets it.
    /// </summary>
    [TestCase("Iterator.zip([other, iterable, { get [Symbol.iterator]() { return fail(); } }]);")]
    [TestCase("Iterator.zip(listOf(iterable, { get [Symbol.iterator]() { return fail(); } }));")]
    [TestCase("Iterator.zip([other, iterable, { [Symbol.iterator]() { return { next: fail }; } }]).next();")]
    [TestCase("Iterator.zip([other, iterable, finished], { mode: 'strict' }).next();")]
    [TestCase("Iterator.zip([other, iterable, finished]).next();")]
    [TestCase("Iterator.zip([other, iterable]).return();")]
    [TestCase("const zip = Iterator.zip([other, iterable]); zip.next(); zip.return();")]
    [TestCase("Iterator.zipKeyed({ a: other, b: iterable, get c() { return fail(); } });")]
    [TestCase("const flat = Iterator.from(other).flatMap(() => iterable); flat.next(); flat.return();")]
    [TestCase("for (const x of other) { for (const y of iterable) { fail(); } }")]
    public void AHostExceptionFromReturnLeavesNoOtherIteratorOpen(string statements)
    {
        using var harness = new Harness("HostException");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script("""
            var closed = 0;
            const other = { [Symbol.iterator]() { return { next() { return { value: 1, done: false }; }, return() { closed++; return {}; } }; } };
            function listOf(...items) {
                return {
                    [Symbol.iterator]() {
                        return { next() { return { value: items.shift(), done: false }; }, return() { closed++; return {}; } };
                    },
                };
            }
            try {
            """ + statements + " } catch (e) { }")));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the host's own");
        harness.ReturnCalls.Should().Be(1);
        harness.Engine.Evaluate("closed").Should().Be(1);
    }

    /// <summary>
    /// A limit that every <c>return</c> of a long list reaches ends the close at the second one, which is closed for the
    /// first. So the list cannot make the engine recurse once for each of its iterators.
    /// </summary>
    [TestCase("Iterator.zip(list).return();")]
    [TestCase("Iterator.zip([...list, { get [Symbol.iterator]() { return fail(); } }]);")]
    [TestCase("Iterator.zip([iterable, ...list, { get [Symbol.iterator]() { return deep(1000); } }]);", 1)]
    public void ALimitInEveryReturnOfALongListEndsTheClose(string statements, int returnCalls = 2)
    {
        using var harness = new Harness("MaxRecursionDepth");

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            "const list = Array.from({ length: 500 }, () => iterable); " + statements)));

        thrown.Should().BeOfType<RecursionDepthOverflowException>();
        harness.ReturnCalls.Should().Be(returnCalls);
    }

    /// <summary>The array limit of the asynchronous <c>toArray</c> is raised after the close, and reaches the host too.</summary>
    [Test]
    public void AHostExceptionFromReturnDoesNotReplaceTheArrayLimitOfAnAsyncToArray()
    {
        using var harness = new Harness("HostException");
        var engine = harness.Engine;

        var thrown = Caught.Exception(() => engine.Evaluate(harness.Script("AsyncIterator.from(asyncIterable).toArray();")));

        thrown.Should().BeOfType<MemoryLimitExceededException>();
        harness.ReturnCalls.Should().Be(1);
    }

    /// <summary>
    /// Each row's trip, run outside any close, ends the run with the exception the matrix expects, so a row that fails
    /// says something about the close rather than about the trip.
    /// </summary>
    [TestCaseSource(nameof(BoundRows))]
    public void EachTripEndsARunOutsideAnyClose(string bound)
    {
        using var harness = new Harness(bound);

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script("trip();")));

        thrown.Should().BeOfType(harness.Expected!);
    }

    /// <summary>
    /// A bound tripping inside a dispose that a throw completion runs ends the run too. DisposeResources only ever caught
    /// a script's throw, so this held before the close sites were fixed; it is pinned beside them.
    /// </summary>
    [TestCaseSource(nameof(BoundRows))]
    public void AConstraintThatTripsInsideADisposeEndsTheRun(string bound)
    {
        using var harness = new Harness(bound);

        var thrown = Caught.Exception(() => harness.Engine.Evaluate(harness.Script(
            "try { using r = { [Symbol.dispose]() { reached(); trip(); } }; fail(); } catch (e) { }")));

        thrown.Should().BeOfType(harness.Expected!);
        harness.ReturnCalls.Should().Be(1);
    }

    private const string ClosedByAThrow = """
        const iterable = { [Symbol.iterator]() { return { next() { return { done: false }; }, return: hostReturn }; } };
        let caught;
        try { for (const x of iterable) { throw new Error('body'); } } catch (e) { caught = e.message; }
        caught
        """;

    /// <summary>
    /// The exception that arrives is the host's own object, also when its type is one that Jint raises for a limit and
    /// when the host function is the <c>return</c> itself.
    /// </summary>
    [Test]
    public void TheHostGetsTheExceptionItsReturnThrew()
    {
        var exception = new TimeoutException("the host's own");
        var engine = new Engine();
        engine.SetValue("hostReturn", new Func<object>(() => throw exception));

        Caught.Exception(() => engine.Evaluate(ClosedByAThrow)).Should().BeSameAs(exception);
    }

    /// <summary>
    /// With <c>CatchClrExceptions</c> a host exception is an error of the script, and the throw that closes the iterator
    /// wins over it as over any other (IteratorClose step 5).
    /// </summary>
    [Test]
    public void AHostExceptionThatScriptMayCatchIsStillDiscarded()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("hostReturn", new Func<object>(() => throw new InvalidOperationException("the host's own")));

        engine.Evaluate(ClosedByAThrow).Should().Be("body");
    }

    /// <summary>
    /// A <c>Dispose</c> of the host is no <c>return</c>: it releases a collection after the close, and the throw that
    /// closes the iterator wins over what it throws.
    /// </summary>
    [TestCase("for (const x of items) { throw new Error('body'); }")]
    [TestCase("for await (const x of items) { throw new Error('body'); }")]
    [TestCase("await Array.fromAsync(items, () => { throw new Error('body'); });")]
    [TestCase("Array.from(items, () => { throw new Error('body'); });")]
    [TestCase("const it = items[Symbol.iterator](); it.next(); Iterator.prototype.map.call(it, 'no function');")]
    public async Task ADisposeOfTheHostStillLosesToTheThrow(string statements)
    {
        var items = new FailingDispose();
        var engine = new Engine();
        engine.SetValue("items", items);

        var caught = await engine.EvaluateAsync("(async () => { try { " + statements + " } catch (e) { return e.name; } })()");

        caught.AsString().Should().BeOneOf("Error", "TypeError");
        items.Disposed.Should().Be(1);
    }

    private sealed class FailingDispose : IEnumerable<int>
    {
        public int Disposed { get; private set; }

        public IEnumerator<int> GetEnumerator()
        {
            try
            {
                yield return 1;
                yield return 2;
            }
            finally
            {
                Disposed++;
                Fail();
            }
        }

        private static void Fail() => throw new InvalidOperationException("the host's Dispose");

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// The site in its context, inside a <c>try</c> whose <c>catch</c> runs <paramref name="handler"/>, or with no
    /// <c>try</c> at all for a <see langword="null"/> one.
    /// </summary>
    private static Site SiteOf(string site) => SyncSites.TryGetValue(site, out var sync) ? sync : AsyncSites[site];

    private static string Place(string site, string context, string? handler)
    {
        var statements = SiteOf(site).Statements;
        var body = handler is null ? statements : "try { " + statements + " } catch (e) { " + handler + " }";
        return Contexts[context].Replace("/*BODY*/", body);
    }

    /// <summary>One engine configured for one row, and what that row's <c>return</c> runs.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly string _trip;

        public Harness(string bound)
        {
            Action<Options>? configure = null;
#if NET8_0_OR_GREATER
            var clock = new FakeTimeProvider();
#endif
            switch (bound)
            {
                case "LimitStatements":
                    configure = options => options.LimitStatements(1_000);
                    _trip = "spin();";
                    Expected = typeof(StatementsCountOverflowException);
                    break;
                case "ObserveCancellation":
                    configure = options => options.ObserveCancellation(_cancellation.Token);
                    _trip = "cancel(); spin();";
                    Expected = typeof(ExecutionCanceledException);
                    break;
                case "MaxRecursionDepth":
                    configure = options => options.Constraints.MaxRecursionDepth = 32;
                    _trip = "deep(1000);";
                    Expected = typeof(RecursionDepthOverflowException);
                    break;
                case "MaxArraySize":
                    configure = options => options.Constraints.MaxArraySize = 1_000;
                    _trip = "new Array(5000);";
                    Expected = typeof(MemoryLimitExceededException);
                    break;
#if NET8_0_OR_GREATER
                case "LimitExecutionTime":
                    configure = options =>
                    {
                        options.Constraints.TimeProvider = clock;
                        options.LimitExecutionTime(TimeSpan.FromMinutes(1));
                    };
                    _trip = "advanceTheClock(); spin();";
                    Expected = typeof(TimeoutException);
                    break;
                case "LimitMemory":
                    configure = options => options.LimitMemory(8_000_000);
                    _trip = "const kept = []; for (let i = 0; i < 20000; i++) { kept.push(new Array(256).fill(i)); }";
                    Expected = typeof(MemoryLimitExceededException);
                    break;
#endif
                case "HostException":
                    // The limits are for the rows in which something else is leaving already.
                    configure = options =>
                    {
                        options.Constraints.MaxRecursionDepth = 32;
                        options.Constraints.MaxArraySize = 1_000;
                    };
                    _trip = "stop();";
                    Expected = typeof(InvalidOperationException);
                    break;
                case "throw":
                    _trip = "throw new Error('from return');";
                    break;
                case "StackOverflowGuard":
                    _trip = "(function overflow() { return 1 + overflow(); })();";
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(bound), bound, null);
            }

            Engine = configure is null ? new Engine() : new Engine(configure);
            Engine.SetValue("reached", new Action(() => ReturnCalls++));
            Engine.SetValue("cancel", new Action(_cancellation.Cancel));
            Engine.SetValue("stopFirst", new Action(() => throw new InvalidOperationException("the first")));
            Engine.SetValue("stop", new Action(() => throw new InvalidOperationException("the host's own")));
#if NET8_0_OR_GREATER
            Engine.SetValue("advanceTheClock", new Action(() => clock.Advance(TimeSpan.FromHours(1))));
#endif
        }

        public Engine Engine { get; }

        /// <summary>The exception the bound ends a run with; <see langword="null"/> for a control.</summary>
        public Type? Expected { get; }

        public int ReturnCalls { get; private set; }

        public string Script(string statements) => Prelude + "function trip() { " + _trip + " }\n" + statements;

        public void Dispose() => _cancellation.Dispose();
    }
}
