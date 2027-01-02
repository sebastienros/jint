#nullable enable

using System.Text.RegularExpressions;
using System.Threading;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
#if NET8_0_OR_GREATER
using Microsoft.Extensions.Time.Testing;
#endif

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A built-in's loop runs no statement of its own, and when each step is a regular expression match or a call
/// to a native function none runs inside it either. These pin that a time limit, a cancellation and a memory
/// limit still reach the loop after any one step, however few steps there are
/// (<see href="https://github.com/sebastienros/jint/issues/4894">#4894</see>).
/// </summary>
/// <remarks>
/// No test measures how long anything took. The callback rows count the calls made after the limit was passed,
/// and the regular expression rows put a match that cannot finish behind one that can, so which exception
/// arrives says whether the check ran between the two.
/// </remarks>
public class HostNativeStepConstraintTests
{
    /// <summary>
    /// Longer than the 16 ms the coarse clock that paces the check takes to move, so a step that sleeps this
    /// long is always followed by a check.
    /// </summary>
    private static readonly TimeSpan PastAClockTick = TimeSpan.FromMilliseconds(50);

    private const int PassesTheLimitAt = 3;

    [TestCase("[1, 2, 3, 4, 5, 6].map(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].filter(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].forEach(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].some(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].every(pass)")]
    [TestCase("[1, 2, 3, 4, 5, 6].find(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].findLast(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].flatMap(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].reduce(step, 0)")]
    [TestCase("[1, 2, 3, 4, 5, 6].reduceRight(step, 0)")]
    [TestCase("Array.prototype.map.call({ length: 6, 0: 1, 1: 1, 2: 1, 3: 1, 4: 1, 5: 1 }, step)")]
    [TestCase("Array.from([1, 2, 3, 4, 5, 6], step)")]
    [TestCase("Array.from({ length: 6 }, step)")]
    [TestCase("Object.groupBy([1, 2, 3, 4, 5, 6], step)")]
    [TestCase("new Map([[1, 1], [2, 2], [3, 3], [4, 4], [5, 5], [6, 6]]).forEach(step)")]
    [TestCase("new Set([1, 2, 3, 4, 5, 6]).forEach(step)")]
    [TestCase("new Set([1, 2, 3, 4, 5, 6]).isSubsetOf({ size: 9, has: pass, keys() { } })")]
    [TestCase("new Uint8Array(6).map(step)")]
    [TestCase("new Uint8Array(6).forEach(step)")]
    [TestCase("Uint8Array.from([1, 2, 3, 4, 5, 6], step)")]
    [TestCase("new Uint8Array(6).sort(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().forEach(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().some(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().every(pass)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().find(step)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().reduce(step, 0)")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().filter(step).toArray()")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().map(step).toArray()")]
    [TestCase("[1, 2, 3, 4, 5, 6].values().flatMap(list).toArray()")]
    [TestCase("Iterator.concat(...Array(6).fill({ [Symbol.iterator]: open })).toArray()")]
    [TestCase("JSON.stringify([1, 2, 3, 4, 5, 6], echo)")]
    [TestCase("JSON.parse('[1, 2, 3, 4, 5, 6]', step)")]
    [TestCase("'aaaaaa'.replaceAll('a', step)")]
    [TestCase("'aaaaaa'.replace(/a/g, step)")]
    [TestCase("'aaaaaa'.replace(/a/gu, step)")]
    [TestCase("'aaaaaa'.replace(/a/gy, step)")]
    public void ACancellationDuringANativeCallbackStopsTheLoopAfterThatCall(string script)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token));
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();

        calls().Should().Be(PassesTheLimitAt);
    }

    /// <summary>The same loop with no script on the stack at all: the host calls the built-in itself.</summary>
    [Test]
    public void ACancellationStopsABuiltInTheHostCallsDirectly()
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token));
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);
        var array = engine.Evaluate("[1, 2, 3, 4, 5, 6]");
        var map = engine.Evaluate("Array.prototype.map");

        Invoking(() => engine.Call(map, array, [engine.GetValue("step")]))
            .Should().ThrowExactly<ExecutionCanceledException>();

        calls().Should().Be(PassesTheLimitAt);
    }

    [Test]
    public void AMemoryLimitStopsALoopOverANativeCallbackThatAllocates()
    {
        var engine = new Engine(options => options.LimitMemory(16_000_000));
        var kept = new List<byte[]>();
        var calls = CountCalls(engine, onLimit: () => kept.Add(new byte[32_000_000]));

        Invoking(() => engine.Evaluate("[1, 2, 3, 4, 5, 6].map(step)"))
            .Should().ThrowExactly<MemoryLimitExceededException>();

        calls().Should().Be(PassesTheLimitAt);
    }

    /// <summary>
    /// The first match ends at once and the second never does. The token is cancelled from the start, so an
    /// engine that looks between them reports the cancellation, and one that scans on reports the timeout of
    /// the second match.
    /// </summary>
    [TestCase("subject.split(/!|(?:b|b)+d/)")]
    [TestCase("subject.split(/(!)|(?:b|b)+d/)")]
    [TestCase("subject.match(/!|(?:b|b)+d/g)")]
    [TestCase("subject.match(/!|(?:b|b)+d/gu)")]
    [TestCase("subject.match(/!|(?:b|b)+d/gy)")]
    [TestCase("[...subject.matchAll(/!|(?:b|b)+d/g)]")]
    [TestCase("subject.replace(/!|(?:b|b)+d/g, 'x')")]
    [TestCase("subject.replace(/!|(?:b|b)+d/gy, 'x')")]
    [TestCase("subject.replace(/!|(?:b|b)+d/g, '[$&]')")]
    [TestCase("subject.replace(/!|(?:b|b)+d/g, Boolean)")]
    [TestCase("subject.replaceAll(/!|(?:b|b)+d/g, 'x')")]
    [TestCase("subject.split(host)")]
    [TestCase("subject.match(hostG)")]
    [TestCase("subject.match(hostGY)")]
    [TestCase("[...subject.matchAll(hostG)]")]
    [TestCase("subject.replace(hostG, 'x')")]
    [TestCase("subject.replace(hostG, '[$&]')")]
    [TestCase("subject.replace(hostG, Boolean)")]
    public void ACancellationIsSeenBetweenTwoMatches(string script)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var regexTimeout = TimeSpan.FromMilliseconds(100);
        var engine = new Engine(options =>
        {
            options.ObserveCancellation(cancellation.Token);
            options.Constraints.RegexTimeout = regexTimeout;
        });
        engine.SetValue("subject", "!" + new string('b', 40) + "?d");

        // Built here and not by the script, since calling into the host is a check of its own.
        engine.SetValue("host", HostRegExp(""));
        engine.SetValue("hostG", HostRegExp("g"));
        engine.SetValue("hostGY", HostRegExp("gy"));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();

        JsRegExp HostRegExp(string flags)
            => engine.Intrinsics.RegExp.Construct(new Regex("!|(b+)+$", RegexOptions.None, regexTimeout), "!|(b+)+$", flags);
    }

    [TestCase("/a/.test('a')")]
    [TestCase("/a/g.test('a')")]
    [TestCase("/a/u.test('a')")]
    [TestCase("/a/.exec('a')")]
    [TestCase("/a/g.exec('a')")]
    [TestCase("'a'.search(/a/)")]
    [TestCase("'a!b!c'.split(/!/)")]
    public void ACancellationIsSeenAfterASingleMatch(string script)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();
    }

    /// <summary>
    /// The two shapes of the issue: each match takes milliseconds and there are enough of them for seconds of work
    /// against a tenth of a second.
    /// </summary>
    [TestCase("(('a'.repeat(16) + '!').repeat(2000) + 'b').split(/(?:a|a)*b|!/).length")]
    [TestCase("var re = /^(?:(?=a)a|a)*b/; new Array(2000).fill('a'.repeat(12) + '!b').map(re.test, re).length")]
    public void AnExecutionTimeoutStopsALoopOfSlowMatches(string script)
    {
        var engine = new Engine(options => options.LimitExecutionTime(TimeSpan.FromMilliseconds(100)));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<TimeoutException>();
    }

    /// <summary>
    /// The check is paced by a clock, so a statement budget must not feel it: the same script would otherwise
    /// pass on a fast machine and fail on a slow one.
    /// </summary>
    [Test]
    public void ASlowNativeCallbackIsNotChargedToTheStatementBudget()
    {
        var engine = new Engine(options =>
        {
            options.LimitStatements(1);
            options.LimitExecutionTime(TimeSpan.FromMinutes(5));
        });
        var calls = CountCalls(engine, onLimit: static () => { });

        engine.Evaluate("[1, 2, 3, 4, 5, 6].map(step).length").AsNumber().Should().Be(6);

        calls().Should().Be(6);
    }

    /// <summary>
    /// A built-in's loop charges one statement for every ten thousand steps. The dense lane of <c>map</c> and most
    /// iterator helpers did not. A lazy helper takes the steps of its source out of sight of the loop consuming it:
    /// many for one of its own, or none of its own at all.
    /// </summary>
    [TestCase("source.map(Boolean).length")]
    [TestCase("source.filter(Boolean).length")]
    [TestCase("source.values().forEach(Boolean)")]
    [TestCase("source.values().some(isNaN)")]
    [TestCase("source.values().every(Boolean)")]
    [TestCase("source.values().find(isNaN)")]
    [TestCase("source.values().reduce(Boolean)")]
    [TestCase("source.values().reduce(Boolean, 0)")]
    [TestCase("source.values().toArray()")]
    [TestCase("source.values().includes(0)")]
    [TestCase("source.values().join('')")]
    [TestCase("source.values().filter(isNaN).next()")]
    [TestCase("source.values().filter(isNaN).forEach(Boolean)")]
    [TestCase("source.values().drop(Infinity).next()")]
    [TestCase("source.values().flatMap(Array.prototype.values.bind([])).next()")]
    [TestCase("source.values().chunks(200000).next()")]
    [TestCase("source.values().chunks(9999).forEach(Boolean)")]
    [TestCase("source.values().windows(200000).next()")]
    public void AStatementBudgetBoundsALongLoopOverANativeCallback(string script)
    {
        var engine = new Engine(options => options.LimitStatements(3));
        engine.SetValue("source", new JsArray(engine, Enumerable.Repeat<JsValue>(JsBoolean.True, 100_000).ToArray()));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<StatementsCountOverflowException>();
    }

    /// <summary>
    /// The same for the built-ins that take their elements from an iterator or a Set.
    /// </summary>
    [TestCase("set.difference(same)")]
    [TestCase("set.isDisjointFrom(others)")]
    [TestCase("set.intersection(same)")]
    [TestCase("set.symmetricDifference(same)")]
    [TestCase("set.isSubsetOf(same)")]
    [TestCase("set.isSupersetOf(same)")]
    [TestCase("new Set().union(set)")]
    [TestCase("set.difference({ size: Infinity, has: isNaN, keys() { } })")]
    [TestCase("set.isDisjointFrom({ size: Infinity, has: isNaN, keys() { } })")]
    [TestCase("set.intersection({ size: Infinity, has: isNaN, keys() { } })")]
    [TestCase("set.isSubsetOf({ size: Infinity, has: isFinite, keys() { } })")]
    [TestCase("set.difference({ size: 1, has: isNaN, keys })")]
    [TestCase("new Set(['a', 'b']).isDisjointFrom({ size: 1, has: isNaN, keys })")]
    [TestCase("new Set([1, 2]).intersection({ size: 1, has: isNaN, keys })")]
    [TestCase("set.symmetricDifference({ size: 1, has: isNaN, keys })")]
    [TestCase("set.isSupersetOf({ size: 1, has: isNaN, keys })")]
    [TestCase("Iterator.concat(...lists).next()")]
    [TestCase("Iterator.zip(lists)")]
    [TestCase("Iterator.zipKeyed(lists)")]
    [TestCase("Promise.all(source)")]
    [TestCase("Promise.allSettled(source)")]
    [TestCase("Promise.any(source)")]
    [TestCase("Promise.race(source)")]
    [TestCase("Promise.allKeyed(source)")]
    [TestCase("new Uint8Array(source.values())")]
    [TestCase("Uint8Array.from(source.values())")]
    [TestCase("new AggregateError(source)")]
    [TestCase("Math.sumPrecise(numbers)")]
    [TestCase("new Intl.ListFormat().format(source.join().split(','))")]
    [TestCase("new Set(source.values())")]
    [TestCase("new WeakSet(lists.values())")]
    [TestCase("Array.from(source.values())")]
    [TestCase("(([...rest]) => rest)(source.values())")]
    public void AStatementBudgetBoundsALongLoopOverAnIteratorOrASet(string script)
        => Invoking(() => RunOverCollections(script, statements: 3)).Should().ThrowExactly<StatementsCountOverflowException>();

    /// <summary>
    /// The spread of an array reads each element from the first hole on by itself, and a hole costs a script nothing to
    /// make. The limit is passed while the first hole is read, and nobody may read the last one.
    /// </summary>
    [TestCase("[...holes]")]
    [TestCase("[0, ...holes, 1]")]
    [TestCase("f(...holes)")]
    [TestCase("new Base(...holes)")]
    [TestCase("new Derived()")]
    public void ACancellationStopsTheSpreadOfAnArrayWithHoles(string script)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token));

        SpreadHoles(engine, script, onFirst: cancellation.Cancel).Should().BeOfType<ExecutionCanceledException>();
    }

#if NET8_0_OR_GREATER
    [TestCase("[...holes]")]
    [TestCase("f(...holes)")]
    [TestCase("new Derived()")]
    public void ATimeLimitStopsTheSpreadOfAnArrayWithHoles(string script)
    {
        var clock = new FakeTimeProvider();
        var engine = new Engine(options =>
        {
            options.Constraints.TimeProvider = clock;
            options.LimitExecutionTime(TimeSpan.FromSeconds(1));
        });

        SpreadHoles(engine, script, onFirst: () => clock.Advance(TimeSpan.FromSeconds(2))).Should().BeOfType<TimeoutException>();
    }
#endif

    [TestCase("[...holes]")]
    [TestCase("f(...holes)")]
    [TestCase("new Derived()")]
    public void AStatementBudgetBoundsTheSpreadOfAnArrayWithHoles(string script)
    {
        var engine = new Engine(options => options.LimitStatements(5));

        SpreadHoles(engine, script, onFirst: static () => { }).Should().BeOfType<StatementsCountOverflowException>();
    }

    private static Exception? SpreadHoles(Engine engine, string script, Action onFirst)
    {
        var lastWasRead = false;
        engine.SetValue("first", new ClrFunction(engine, "first", (_, _) =>
        {
            onFirst();
            return JsValue.Undefined;
        }));
        engine.SetValue("last", new ClrFunction(engine, "last", (_, _) =>
        {
            lastWasRead = true;
            return JsValue.Undefined;
        }));
        engine.Execute("const holes = new Array(100000); function f() { }");
        engine.Execute("class Base { } class Derived extends Base { constructor() { super(...holes); } }");
        engine.Execute("Object.defineProperty(Array.prototype, 0, { get: first }); Object.defineProperty(Array.prototype, 99999, { get: last });");

        var exception = Caught.Exception(() => engine.Evaluate(script));

        lastWasRead.Should().BeFalse("the spread has to stop, but ended with {0}", exception?.Message);
        return exception;
    }

    /// <summary>
    /// What the charge comes to for 100,000 elements: ten statements for each loop over them, the consumer's and that
    /// of every lazy helper before it, and one for the script itself. Many short loops are charged as one long one is.
    /// </summary>
    [TestCase("source.values().forEach(Boolean)", 11)]
    [TestCase("source.values().filter(Boolean).forEach(Boolean)", 21)]
    [TestCase("new Set().union(set)", 11)]
    [TestCase("set.isSubsetOf(same)", 11)]
    [TestCase("Promise.race(source)", 11)]
    [TestCase("Iterator.zip(lists)", 11)]
    [TestCase("Iterator.zip(lists, { mode: 'longest' }).next()", 21)]
    [TestCase("Iterator.concat(...lists).next()", 21)]
    [TestCase("lists.values().flatMap(Array.prototype.values.call.bind(Array.prototype.values)).next()", 11)]
    public void ABuiltInChargesOneStatementForEveryTenThousandSteps(string script, int statements)
    {
        Invoking(() => RunOverCollections(script, statements)).Should().NotThrow();
        Invoking(() => RunOverCollections(script, statements - 1)).Should().ThrowExactly<StatementsCountOverflowException>();
    }

    /// <summary>
    /// How far one call got towards its next check must not be what a later call on the same engine is charged for.
    /// </summary>
    [Test]
    public void WhatAnEntryIsChargedDoesNotDependOnTheOneBefore()
    {
        var engine = new Engine(options => options.LimitStatements(1));
        engine.SetValue("source", new JsArray(engine, Enumerable.Repeat<JsValue>(JsBoolean.True, 9_000).ToArray()));

        for (var i = 0; i < 5; i++)
        {
            Invoking(() => engine.Evaluate("Promise.race(source)")).Should().NotThrow();
        }
    }

    private static void RunOverCollections(string script, int statements)
    {
        var engine = new Engine(options => options.LimitStatements(1_000));
        engine.SetValue("source", Of(static _ => JsBoolean.True));
        engine.SetValue("numbers", Of(static i => JsNumber.Create(i)));
        engine.SetValue("lists", Of(_ => new JsArray(engine)));
        engine.Execute("""
            const set = new Set(numbers), same = new Set(numbers), others = new Set(numbers.map(String));
            const keys = Array.prototype.values.bind(numbers);
            """);

        engine.Constraints.Find<MaxStatementsConstraint>()!.MaxStatements = statements;
        engine.Evaluate(script);

        JsArray Of(Func<int, JsValue> element) => new(engine, Enumerable.Range(0, 100_000).Select(element).ToArray());
    }

    /// <summary>
    /// The limit leaves the loop as a throwing callback does, so the iterator is closed.
    /// </summary>
    [TestCase("source.forEach(Boolean)")]
    [TestCase("source.reduce(Boolean, 0)")]
    [TestCase("source.drop(Infinity).next()")]
    [TestCase("Iterator.concat({ [Symbol.iterator]: () => source }).drop(Infinity).next()")]
    [TestCase("Iterator.zip([source]).drop(Infinity).next()")]
    [TestCase("[...source]")]
    [TestCase("Array.from(source)")]
    [TestCase("new Set(source)")]
    [TestCase("new Set().union({ size: 1, has: isNaN, keys: () => source })")]
    [TestCase("new Uint8Array(source)")]
    [TestCase("Promise.all(source)")]
    [TestCase("Promise.any(source)")]
    [TestCase("(([...rest]) => rest)(source)")]
    public void AStatementBudgetThatStopsABuiltInClosesTheIterator(string script)
    {
        var closed = 0;
        var engine = new Engine(options => options.LimitStatements(3));
        var step = engine.Evaluate("({ value: true, done: false })");
        var source = new JsObject(engine);
        source.Set("next", new ClrFunction(engine, "next", (_, _) => step));
        source.Set("return", new ClrFunction(engine, "return", (_, _) =>
        {
            closed++;
            return step;
        }));
        engine.SetValue("source", source);
        engine.Evaluate("Object.setPrototypeOf(source, Iterator.prototype)");

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<StatementsCountOverflowException>();

        closed.Should().Be(1);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// A getter the host reads between two entries has the whole time limit again, however long ago the last
    /// entry ended. The limit reads a clock that only this test moves, so a machine that stalls cannot use it up.
    /// </summary>
    [Test]
    public void AMatchInAGetterTheHostReadsIsNotMeasuredAgainstTheLastEntrysDeadline()
    {
        var clock = new FakeTimeProvider();
        var budget = TimeSpan.FromMilliseconds(100);
        var engine = new Engine(options =>
        {
            options.Constraints.TimeProvider = clock;
            options.LimitExecutionTime(budget);
        });
        var value = engine.Evaluate("({ get matches() { return /a/.test('a'); } })").AsObject();
        clock.Advance(budget + budget);

        // The clock that paces the check is the machine's own.
        Thread.Sleep(PastAClockTick);

        value.Get("matches").AsBoolean().Should().BeTrue();
    }
#endif

    /// <summary>
    /// The continuation of an asynchronous call runs outside the entry too, and a cancellation spans both.
    /// </summary>
    [Test]
    public async Task ACancellationStopsALoopInTheContinuationOfAnAsyncCall()
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options =>
        {
            options.ObserveCancellation(cancellation.Token);
            options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling;
        });
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);
        var released = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SetValue("released", new Func<Task<int>>(() => released.Task));

        var evaluation = engine.EvaluateAsync("(async () => { await released(); [1, 2, 3, 4, 5, 6].map(step); })()");
        released.SetResult(0);

        var exception = await Caught.ExceptionAsync(() => evaluation);
        exception.Should().BeOfType<ExecutionCanceledException>("the call ended with {0}", exception?.Message);
        calls().Should().Be(PassesTheLimitAt);
    }

    [TestCase("'a!b!c'.match(/!/g).join()", "!,!")]
    [TestCase("'abc'.match(/!/g) + ''", "null")]
    [TestCase("'aab'.match(/a/gy).join()", "a,a")]
    [TestCase("'baa'.match(/a/gy) + ''", "null")]
    [TestCase("'ab'.match(/x*/g).length + ''", "3")]
    [TestCase("'ab'.match(/x*/gy).length + ''", "3")]
    [TestCase("'a!b!c'.match(host('!', 'g')).join()", "!,!")]
    [TestCase("'abc'.match(host('!', 'g')) + ''", "null")]
    [TestCase("'aab'.match(host('a', 'gy')).join()", "a,a")]
    [TestCase("'baa'.match(host('a', 'gy')) + ''", "null")]
    [TestCase("'ab'.match(host('x*', 'g')).length + ''", "3")]
    [TestCase("'ab'.match(host('x*', 'gy')).length + ''", "3")]
    [TestCase("'a!b!c'.replace(host('!', 'g'), '-')", "a-b-c")]
    [TestCase("'a!b!c'.replace(host('!', ''), '-')", "a-b!c")]
    [TestCase("'ab'.replace(host('x*', 'g'), '-')", "-a-b-")]
    [TestCase("'a!b!c'.replace(/!/g, '-')", "a-b-c")]
    [TestCase("'a!b!c'.replace(/!/, '-')", "a-b!c")]
    [TestCase("'ab'.replace(/x*/g, '-')", "-a-b-")]
    public void AnEngineWithALimitAnswersAsOneWithout(string script, string expected)
    {
        Answer(new Engine(options => options.LimitExecutionTime(TimeSpan.FromMinutes(5)))).Should().Be(expected);
        Answer(new Engine()).Should().Be(expected);

        string Answer(Engine engine)
        {
            engine.SetValue("host", new Func<string, string, JsValue>((pattern, flags) =>
                engine.Intrinsics.RegExp.Construct(new Regex(pattern), pattern, flags)));
            return engine.Evaluate(script).ToString();
        }
    }

    /// <summary>A regexp on a .NET <see cref="Regex"/> the host built, which no script pattern reaches.</summary>
    private static void SetHostRegex(Engine engine, string pattern, string flags)
        => engine.SetValue("host", engine.Intrinsics.RegExp.Construct(new Regex(pattern), pattern, flags));

    [TestCase("input.replaceAll('a', 'b')")]
    [TestCase("input.replace(host, 'b')")]
    [TestCase("input.replaceAll(host, 'b')")]
    [TestCase("input.replace(host, Boolean)")]
    public void NativeReplacementChargesTheStatementLimit(string script)
    {
        var engine = new Engine(cfg => cfg.LimitStatements(2));
        SetHostRegex(engine, "a", "g");
        engine.SetValue("input", new string('a', 40_000));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<StatementsCountOverflowException>();
    }

    [TestCase("input.replaceAll('a', 'b')")]
    [TestCase("input.replace(host, 'b')")]
    [TestCase("input.replace(host, Boolean)")]
    public void NativeReplacementBelowTheCheckIntervalChargesNothing(string script)
    {
        var engine = new Engine(cfg => cfg.LimitStatements(2));
        SetHostRegex(engine, "a", "g");
        engine.SetValue("input", new string('a', 9_999));

        Invoking(() => engine.Evaluate(script)).Should().NotThrow();
    }

    // The statement limit would end the scan first if the array size were checked only when it is over.
    [TestCase("/a/g", "g")]
    [TestCase("/a/gy", "g")]
    [TestCase("host", "g")]
    [TestCase("host", "gy")]
    [TestCase("host", "gu")]
    public void GlobalMatchChecksTheArraySizeWhileItScans(string regexp, string hostFlags)
    {
        var engine = new Engine(cfg => cfg.LimitStatements(2).Constraints.MaxArraySize = 4);
        SetHostRegex(engine, "a", hostFlags);

        engine.SetValue("input", "aaaa");
        engine.Evaluate($"input.match({regexp}).length").Should().Be(4);

        engine.SetValue("input", new string('a', 40_000));
        Invoking(() => engine.Evaluate($"input.match({regexp})")).Should().ThrowExactly<MemoryLimitExceededException>();
    }

    /// <summary>A custom <c>exec</c> may never answer null, so only the array size ends this match.</summary>
    [Test]
    public void GlobalMatchChecksTheArraySizeWithACustomExec()
    {
        var engine = new Engine(cfg =>
        {
            cfg.LimitStatements(10);
            cfg.Constraints.MaxArraySize = 4;
        });

        Invoking(() => engine.Evaluate("var re = /a/g; re.exec = Array.of.bind(null, 'a'); 'a'.match(re)"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
    }

    [TestCase("a", "b")]
    [TestCase("a", "")]
    [TestCase("ab", "longer than the match")]
    [TestCase("ab", "[$&]")]
    [TestCase("", "-")]
    [TestCase("x", "b")]
    public void ReplaceAllWithALimitAnswersAsWithoutOne(string search, string replacement)
    {
        var input = string.Concat(Enumerable.Repeat("abc", 12_000));
        var expected = Answer(new Engine());

        Answer(new Engine(options => options.LimitExecutionTime(TimeSpan.FromMinutes(5)))).Should().Be(expected);
        if (search.Length > 0 && replacement != "[$&]")
        {
            expected.Should().Be(input.Replace(search, replacement));
        }

        string Answer(Engine engine)
            => engine.SetValue("input", input).SetValue("search", search).SetValue("replacement", replacement)
                .Evaluate("input.replaceAll(search, replacement)").AsString();
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// The replacement is long, so the memory limit has to be seen well before ten thousand matches.
    /// </summary>
    [Test]
    public void AMemoryLimitStopsReplaceAllWithALongReplacement()
    {
        var engine = new Engine(options => options.LimitMemory(10_000_000));
        engine.SetValue("input", new string('a', 20_000));
        engine.SetValue("replacement", new string('b', 10_000));
        var before = GC.GetAllocatedBytesForCurrentThread();

        Invoking(() => engine.Evaluate("input.replaceAll('a', replacement)")).Should().ThrowExactly<MemoryLimitExceededException>();

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(200_000_000);
    }
#endif

    /// <summary>
    /// Installs three native callbacks sharing one count: <c>step</c>, whose answer keeps a search going,
    /// <c>pass</c>, whose answer keeps <c>every</c> going, and <c>echo</c>, which answers with the value a JSON
    /// replacer is handed. The call that reaches <see cref="PassesTheLimitAt"/> passes the limit and then
    /// outlasts a tick of the clock.
    /// </summary>
    private static Func<int> CountCalls(Engine engine, Action onLimit)
    {
        var calls = 0;
        engine.SetValue("step", Callback("step", static _ => JsNumber.Create(0)));
        engine.SetValue("pass", Callback("pass", static _ => JsBoolean.True));
        engine.SetValue("echo", Callback("echo", static arguments => arguments[1]));
        var list = engine.Evaluate("[]");
        engine.SetValue("list", Callback("list", _ => list));
        var iterator = engine.Evaluate("[].values()");
        engine.SetValue("open", Callback("open", _ => iterator));
        return () => calls;

        ClrFunction Callback(string name, Func<JsValue[], JsValue> answer) => new(engine, name, (_, arguments) =>
        {
            if (++calls == PassesTheLimitAt)
            {
                onLimit();
                Thread.Sleep(PastAClockTick);
            }

            return answer(arguments);
        });
    }
}
