#nullable enable

using System.Text.RegularExpressions;
using System.Threading;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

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

    [Theory]
    [InlineData("[1, 2, 3, 4, 5, 6].map(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].filter(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].forEach(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].some(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].every(pass)")]
    [InlineData("[1, 2, 3, 4, 5, 6].find(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].findLast(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].flatMap(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].reduce(step, 0)")]
    [InlineData("[1, 2, 3, 4, 5, 6].reduceRight(step, 0)")]
    [InlineData("Array.prototype.map.call({ length: 6, 0: 1, 1: 1, 2: 1, 3: 1, 4: 1, 5: 1 }, step)")]
    [InlineData("Array.from([1, 2, 3, 4, 5, 6], step)")]
    [InlineData("Array.from({ length: 6 }, step)")]
    [InlineData("Object.groupBy([1, 2, 3, 4, 5, 6], step)")]
    [InlineData("new Map([[1, 1], [2, 2], [3, 3], [4, 4], [5, 5], [6, 6]]).forEach(step)")]
    [InlineData("new Set([1, 2, 3, 4, 5, 6]).forEach(step)")]
    [InlineData("new Set([1, 2, 3, 4, 5, 6]).isSubsetOf({ size: 9, has: pass, keys() { } })")]
    [InlineData("new Uint8Array(6).map(step)")]
    [InlineData("new Uint8Array(6).forEach(step)")]
    [InlineData("Uint8Array.from([1, 2, 3, 4, 5, 6], step)")]
    [InlineData("new Uint8Array(6).sort(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().forEach(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().some(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().every(pass)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().find(step)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().reduce(step, 0)")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().filter(step).toArray()")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().map(step).toArray()")]
    [InlineData("[1, 2, 3, 4, 5, 6].values().flatMap(list).toArray()")]
    [InlineData("Iterator.concat(...Array(6).fill({ [Symbol.iterator]: open })).toArray()")]
    [InlineData("JSON.stringify([1, 2, 3, 4, 5, 6], echo)")]
    [InlineData("JSON.parse('[1, 2, 3, 4, 5, 6]', step)")]
    [InlineData("'aaaaaa'.replaceAll('a', step)")]
    [InlineData("'aaaaaa'.replace(/a/g, step)")]
    [InlineData("'aaaaaa'.replace(/a/gu, step)")]
    [InlineData("'aaaaaa'.replace(/a/gy, step)")]
    public void ACancellationDuringANativeCallbackStopsTheLoopAfterThatCall(string script)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();

        calls().Should().Be(PassesTheLimitAt);
    }

    /// <summary>
    /// An iterator helper steps the iterator of an array-like without a call, and the length of that is up to the script.
    /// </summary>
    [Theory]
    [InlineData("endless.drop(Infinity).next()")]
    [InlineData("endless.filter(Boolean).next()")]
    [InlineData("endless.includes(1)")]
    [InlineData("endless.join('')")]
    [InlineData("endless.toArray()")]
    [InlineData("endless.chunks(2 ** 32 - 1).next()")]
    [InlineData("endless.windows(2 ** 32 - 1).next()")]
    [InlineData("endless.some(Boolean)")]
    [InlineData("endless.reduce(Boolean)")]
    [InlineData("endless.flatMap(Array.prototype.values.bind([])).next()")]
    [InlineData("Iterator.zip([endless]).drop(Infinity).next()")]
    public void ACancellationStopsAHelperThatOnlySteps(string script)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));
        engine.Execute("const endless = Array.prototype.values.call({ length: 2 ** 40 });");

        cancellation.CancelAfter(50);

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();
    }

    /// <summary>The same loop with no script on the stack at all: the host calls the built-in itself.</summary>
    [Fact]
    public void ACancellationStopsABuiltInTheHostCallsDirectly()
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);
        var array = engine.Evaluate("[1, 2, 3, 4, 5, 6]");
        var map = engine.Evaluate("Array.prototype.map");

        Invoking(() => engine.Call(map, array, [engine.GetValue("step")]))
            .Should().ThrowExactly<ExecutionCanceledException>();

        calls().Should().Be(PassesTheLimitAt);
    }

#if NET8_0_OR_GREATER
    // Needs the per-thread allocation counter .NET Framework does not have.
    [Fact]
    public void AMemoryLimitStopsALoopOverANativeCallbackThatAllocates()
    {
        var engine = new Engine(options => options.LimitMemory(16_000_000));
        var kept = new List<byte[]>();
        var calls = CountCalls(engine, onLimit: () => kept.Add(new byte[32_000_000]));

        Invoking(() => engine.Evaluate("[1, 2, 3, 4, 5, 6].map(step)"))
            .Should().ThrowExactly<MemoryLimitExceededException>();

        calls().Should().Be(PassesTheLimitAt);
    }
#endif

    /// <summary>
    /// The first match ends at once and the second never does. The token is cancelled from the start, so an
    /// engine that looks between them reports the cancellation, and one that scans on reports the timeout of
    /// the second match.
    /// </summary>
    [Theory]
    [InlineData("subject.split(/!|(?:b|b)+d/)")]
    [InlineData("subject.split(/(!)|(?:b|b)+d/)")]
    [InlineData("subject.match(/!|(?:b|b)+d/g)")]
    [InlineData("subject.match(/!|(?:b|b)+d/gu)")]
    [InlineData("subject.match(/!|(?:b|b)+d/gy)")]
    [InlineData("[...subject.matchAll(/!|(?:b|b)+d/g)]")]
    [InlineData("subject.replace(/!|(?:b|b)+d/g, 'x')")]
    [InlineData("subject.replace(/!|(?:b|b)+d/gy, 'x')")]
    [InlineData("subject.replace(/!|(?:b|b)+d/g, '[$&]')")]
    [InlineData("subject.replace(/!|(?:b|b)+d/g, Boolean)")]
    [InlineData("subject.replaceAll(/!|(?:b|b)+d/g, 'x')")]
    [InlineData("subject.split(host)")]
    [InlineData("subject.match(hostG)")]
    [InlineData("subject.match(hostGY)")]
    [InlineData("[...subject.matchAll(hostG)]")]
    [InlineData("subject.replace(hostG, 'x')")]
    [InlineData("subject.replace(hostG, '[$&]')")]
    [InlineData("subject.replace(hostG, Boolean)")]
    public void ACancellationIsSeenBetweenTwoMatches(string script)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Only a missed cancellation gets here. Not shorter, as it bounds compiling a pattern too, and the first one that
        // needs Jint's own compiler can take a second on a busy machine.
        var regexTimeout = TimeSpan.FromSeconds(10);
        var engine = new Engine(options =>
        {
            options.CancellationToken(cancellation.Token);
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

    [Theory]
    [InlineData("/a/.test('a')")]
    [InlineData("/a/g.test('a')")]
    [InlineData("/a/u.test('a')")]
    [InlineData("/a/.exec('a')")]
    [InlineData("/a/g.exec('a')")]
    [InlineData("'a'.search(/a/)")]
    [InlineData("'a!b!c'.split(/!/)")]
    public void ACancellationIsSeenAfterASingleMatch(string script)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<ExecutionCanceledException>();
    }

    /// <summary>
    /// The two shapes of the issue: each match takes milliseconds and there are enough of them for seconds of work
    /// against a tenth of a second, but fewer than the 10,000 steps after which a loop checks in any case. A plain
    /// pattern runs on .NET's engine, where the lookahead keeps it from being rewritten into one that does not
    /// backtrack, and one with the <c>u</c> flag on Jint's.
    /// </summary>
    [Theory]
    [InlineData("(('a'.repeat(14) + '!').repeat(500) + 'b').split(/(?:(?=a)a|a)*b|!/).length")]
    [InlineData("(('a'.repeat(16) + '!').repeat(500) + 'b').split(/(?:a|a)*b|!/u).length")]
    [InlineData("var re = /^(?:(?=a)a|a)*b/; new Array(2000).fill('a'.repeat(12) + '!b').map(re.test, re).length")]
    [InlineData("var re = /^(?:a|a)*b/u; new Array(2000).fill('a'.repeat(12) + '!b').map(re.test, re).length")]
    public void AnExecutionTimeoutStopsALoopOfSlowMatches(string script)
    {
        var engine = new Engine(options => options.TimeoutInterval(TimeSpan.FromMilliseconds(100)));

        Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<TimeoutException>();
    }

    /// <summary>
    /// The check is paced by a clock, so a statement budget must not feel it: the same script would otherwise
    /// pass on a fast machine and fail on a slow one.
    /// </summary>
    [Fact]
    public void ASlowNativeCallbackIsNotChargedToTheStatementBudget()
    {
        var engine = new Engine(options =>
        {
            options.MaxStatements(1);
            options.TimeoutInterval(TimeSpan.FromMinutes(5));
        });
        var calls = CountCalls(engine, onLimit: static () => { });

        engine.Evaluate("[1, 2, 3, 4, 5, 6].map(step).length").AsNumber().Should().Be(6);

        calls().Should().Be(6);
    }

    /// <summary>
    /// The spread of an array reads each element from the first hole on by itself, and a hole costs a script nothing to
    /// make. The limit is passed while the first hole is read, and nobody may read the last one.
    /// </summary>
    [Theory]
    [InlineData("[...holes]")]
    [InlineData("[0, ...holes, 1]")]
    [InlineData("f(...holes)")]
    [InlineData("new Base(...holes)")]
    [InlineData("new Derived()")]
    public void ACancellationStopsTheSpreadOfAnArrayWithHoles(string script)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));

        SpreadHoles(engine, script, onFirst: cancellation.Cancel).Should().BeOfType<ExecutionCanceledException>();
    }

    [Theory]
    [InlineData("[...holes]")]
    [InlineData("f(...holes)")]
    [InlineData("new Derived()")]
    public void ATimeLimitStopsTheSpreadOfAnArrayWithHoles(string script)
    {
        // Each script that SpreadHoles runs before the spread has to end within the limit on a busy machine too.
        var limit = TimeSpan.FromSeconds(1);
        var engine = new Engine(options => options.TimeoutInterval(limit));

        SpreadHoles(engine, script, onFirst: () => Thread.Sleep(limit + PastAClockTick)).Should().BeOfType<TimeoutException>();
    }

    [Theory]
    [InlineData("[...holes]")]
    [InlineData("f(...holes)")]
    [InlineData("new Derived()")]
    public void AStatementBudgetBoundsTheSpreadOfAnArrayWithHoles(string script)
    {
        var engine = new Engine(options => options.MaxStatements(5));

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

        var exception = Record.Exception(() => engine.Evaluate(script));

        lastWasRead.Should().BeFalse("the spread has to stop, but ended with {0}", exception?.Message);
        return exception;
    }

    /// <summary>
    /// A getter the host reads between two entries runs with the deadline the last entry left behind, so a
    /// match in it has no budget to be measured against.
    /// </summary>
    [Fact]
    public void AMatchInAGetterTheHostReadsIsNotMeasuredAgainstTheLastEntrysDeadline()
    {
        var budget = TimeSpan.FromMilliseconds(100);
        var engine = new Engine(options => options.TimeoutInterval(budget));
        var value = engine.Evaluate("({ get matches() { return /a/.test('a'); } })").AsObject();
        Thread.Sleep(budget + PastAClockTick);

        value.Get("matches").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// The continuation of an asynchronous call runs outside the entry too, and a cancellation spans both.
    /// </summary>
    [Fact]
    public async Task ACancellationStopsALoopInTheContinuationOfAnAsyncCall()
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options =>
        {
            options.CancellationToken(cancellation.Token);
            options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling;
        });
        var calls = CountCalls(engine, onLimit: cancellation.Cancel);
        var released = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SetValue("released", new Func<Task<int>>(() => released.Task));

        var evaluation = engine.EvaluateAsync("(async () => { await released(); [1, 2, 3, 4, 5, 6].map(step); })()");
        released.SetResult(0);

        var exception = await Record.ExceptionAsync(() => evaluation);
        exception.Should().BeOfType<ExecutionCanceledException>("the call ended with {0}", exception?.Message);
        calls().Should().Be(PassesTheLimitAt);
    }

    [Theory]
    [InlineData("'a!b!c'.match(/!/g).join()", "!,!")]
    [InlineData("'abc'.match(/!/g) + ''", "null")]
    [InlineData("'aab'.match(/a/gy).join()", "a,a")]
    [InlineData("'baa'.match(/a/gy) + ''", "null")]
    [InlineData("'ab'.match(/x*/g).length + ''", "3")]
    [InlineData("'ab'.match(/x*/gy).length + ''", "3")]
    [InlineData("'a!b!c'.match(host('!', 'g')).join()", "!,!")]
    [InlineData("'abc'.match(host('!', 'g')) + ''", "null")]
    [InlineData("'aab'.match(host('a', 'gy')).join()", "a,a")]
    [InlineData("'baa'.match(host('a', 'gy')) + ''", "null")]
    [InlineData("'ab'.match(host('x*', 'g')).length + ''", "3")]
    [InlineData("'ab'.match(host('x*', 'gy')).length + ''", "3")]
    [InlineData("'a!b!c'.replace(host('!', 'g'), '-')", "a-b-c")]
    [InlineData("'a!b!c'.replace(host('!', ''), '-')", "a-b!c")]
    [InlineData("'ab'.replace(host('x*', 'g'), '-')", "-a-b-")]
    [InlineData("'a!b!c'.replace(/!/g, '-')", "a-b-c")]
    [InlineData("'a!b!c'.replace(/!/, '-')", "a-b!c")]
    [InlineData("'ab'.replace(/x*/g, '-')", "-a-b-")]
    public void AnEngineWithALimitAnswersAsOneWithout(string script, string expected)
    {
        Answer(new Engine(options => options.TimeoutInterval(TimeSpan.FromMinutes(5)))).Should().Be(expected);
        Answer(new Engine()).Should().Be(expected);

        string Answer(Engine engine)
        {
            engine.SetValue("host", new Func<string, string, JsValue>((pattern, flags) =>
                engine.Intrinsics.RegExp.Construct(new Regex(pattern), pattern, flags)));
            return engine.Evaluate(script).ToString();
        }
    }

    // The statement limit would end the scan first if the array size were checked only when it is over.
    [Theory]
    [InlineData("/a/g", "g")]
    [InlineData("/a/gy", "g")]
    [InlineData("host", "g")]
    [InlineData("host", "gy")]
    [InlineData("host", "gu")]
    public void GlobalMatchChecksTheArraySizeWhileItScans(string regexp, string hostFlags)
    {
        var engine = new Engine(cfg => cfg.MaxStatements(2).Constraints.MaxArraySize = 4);
        engine.SetValue("host", engine.Intrinsics.RegExp.Construct(new Regex("a"), "a", hostFlags));

        engine.SetValue("input", "aaaa");
        engine.Evaluate($"input.match({regexp}).length").Should().Be(4);

        engine.SetValue("input", new string('a', 40_000));
        Invoking(() => engine.Evaluate($"input.match({regexp})")).Should().ThrowExactly<MemoryLimitExceededException>();
    }

    /// <summary>A custom <c>exec</c> may never answer null, so only the array size ends this match.</summary>
    [Fact]
    public void GlobalMatchChecksTheArraySizeWithACustomExec()
    {
        var engine = new Engine(cfg =>
        {
            cfg.MaxStatements(10);
            cfg.Constraints.MaxArraySize = 4;
        });

        Invoking(() => engine.Evaluate("var re = /a/g; re.exec = Array.of.bind(null, 'a'); 'a'.match(re)"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
    }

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
