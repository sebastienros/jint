using System.Buffers;
using System.Diagnostics;
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Json;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

public class HostResultLimitsTests
{
    private const string ConcurrentUseMessage = "*already in use by another thread or has an asynchronous operation in progress*";

    /// <summary>
    /// The budget one host operation gets in <see cref="OperationDeadlineSpansEvaluationAndConversion"/>.
    /// </summary>
    /// <remarks>
    /// On the target frameworks that have <c>TimeProvider</c> the row drives the constraint's clock itself,
    /// so the number is arbitrary and nothing has to fit inside any part of it. On the downlevel leg it is
    /// wall clock, and nothing has to fit inside a <em>slice</em> of it either: the only entry that must
    /// complete is a warm four-hundred-statement evaluation, and the whole budget is its headroom.
    /// </remarks>
    private static readonly TimeSpan OperationBudget = TimeSpan.FromMilliseconds(400);

#if NET8_0_OR_GREATER
    /// <summary>
    /// One tick of <see cref="ManualClock"/>, which is what the deterministic leg of
    /// <see cref="OperationDeadlineSpansEvaluationAndConversion"/> spends to cross the budget. The clock
    /// reports <see cref="TimeSpan.TicksPerSecond"/>, so a constraint tick and a <see cref="TimeSpan"/>
    /// tick are the same thing and the row can straddle the deadline exactly.
    /// </summary>
    private static readonly TimeSpan OneClockTick = TimeSpan.FromTicks(1);
#else
    /// <summary>
    /// How far past <see cref="OperationBudget"/> the host sleeps, so that no timer granularity anywhere
    /// can leave time on a budget the test needs gone.
    /// </summary>
    private static readonly TimeSpan BudgetOverspend = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Absorbs the constraint's truncation of the budget into <see cref="Stopwatch"/> ticks when deciding
    /// whether a throw out of the evaluation entry means the runner stalled or the budget was armed in
    /// the past.
    /// </summary>
    private static readonly TimeSpan AttributionSlack = TimeSpan.FromMilliseconds(1);
#endif

    /// <summary>
    /// A script whose evaluation <em>and</em> whose getter each run well past the interpreter's amortized
    /// check interval (64 statements), so that both the evaluation entry and the conversion entry provably
    /// reach a constraint check rather than merely probably. Without the leading loop the evaluation of a
    /// bare object literal is short enough to slip between two checks, and the entry would then sit inside
    /// the operation without ever consulting its budget.
    /// </summary>
    private const string CheckedEvaluationSource = """
        for (var w = 0; w < 200; w++) {}
        ({ get value() { for (var i = 0; i < 200; i++) {} return 42; } })
        """;

    [Test]
    public void DefaultConversionRemainsUnlimitedAndCompatible()
    {
        var options = new Options();
        using var engine = new Engine(options);
        var value = engine.Evaluate("({ name: 'jint', nested: [1, true, null] })");

        var result = engine.ConvertResult(value)
            .Should().BeAssignableTo<IDictionary<string, object>>().Which;

        result["name"].Should().Be("jint");
        result["nested"].Should().BeEquivalentTo(new object[] { 1d, true, null });
        options.ResultLimits.Should().BeSameAs(ResultLimits.Unlimited);
    }

    [Test]
    public void DepthBoundaryIsInclusive()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ child: { value: 1 } })");

        engine.ConvertResult(value, new ResultLimits { MaxDepth = 2 }).Should().NotBeNull();
        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxDepth = 1 }),
            ResultLimit.Depth,
            maximum: 1,
            observed: 2);
    }

    [Test]
    public void LeafObjectsDoNotConsumeContainerDepth()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ date: new Date(0), boxed: new Number(1), regexp: /x/ })");

        engine.ConvertResult(value, new ResultLimits { MaxDepth = 1 }).Should().NotBeNull();
    }

    [Test]
    public void PropertyBoundaryIsCheckedBeforeGettersRun()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            globalThis.reads = 0;
            ({ get a() { reads++; return 1; }, get b() { reads++; return 2; }, get c() { reads++; return 3; } })
            """);

        engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 3 }).Should().NotBeNull();
        engine.GetValue("reads").AsNumber().Should().Be(3);

        engine.SetValue("reads", 0);
        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 2 }),
            ResultLimit.PropertyCount,
            maximum: 2,
            observed: 3);
        engine.GetValue("reads").AsNumber().Should().Be(0);
    }

    [Test]
    public void StringAndAggregateCharacterLimitsAreIndependent()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ a: '1234', b: '5678' })");

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxStringLength = 3 }),
            ResultLimit.StringLength,
            maximum: 3,
            observed: 4);
        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxOutputCharacters = 9 }),
            ResultLimit.OutputCharacters,
            maximum: 9,
            observed: 10);
    }

    [Test]
    public void ArraysAndTypedArraysAreRejectedBeforeOutputAllocation()
    {
        using var engine = new Engine();

        AssertLimit(
            () => engine.ConvertResult(
                engine.Evaluate("[1, 2, 3]"),
                new ResultLimits { MaxPropertyCount = 2 }),
            ResultLimit.PropertyCount,
            maximum: 2,
            observed: 3);

        AssertLimit(
            () => engine.ConvertResult(
                engine.Evaluate("new Uint32Array(3)"),
                new ResultLimits { MaxOutputBytes = 11 }),
            ResultLimit.OutputBytes,
            maximum: 11,
            observed: 12);
    }

    [Test]
    public void BinaryByteLimitIsCumulativeAndArrayBuffersAreCopied()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            globalThis.buffer = new Uint8Array([1, 2, 3]).buffer;
            ({ first: buffer, second: new Uint8Array([4, 5, 6]).buffer })
            """);

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxOutputBytes = 5 }),
            ResultLimit.OutputBytes,
            maximum: 5,
            observed: 6);

        var bytes = (byte[]) engine.ConvertResult(engine.GetValue("buffer"));
        bytes[0] = 99;
        engine.Evaluate("new Uint8Array(buffer)[0]").AsNumber().Should().Be(1);
    }

    [Test]
    public void FunctionsAndSymbolsAreNotExportedAsEngineAffineValues()
    {
        using var engine = new Engine();

        Invoking(() => engine.ConvertResult(engine.Evaluate("(function () {})")))
            .Should().ThrowExactly<NotSupportedException>();
        Invoking(() => engine.ConvertResult(engine.Evaluate("Symbol('x')")))
            .Should().ThrowExactly<NotSupportedException>();
    }

    [Test]
    public void MapsAndSetsConvertToDetachedClrCollections()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            ({
                map: new Map([['a', 1], ['b', { value: 2 }]]),
                set: new Set(['x', 'y'])
            })
            """);

        var result = (Dictionary<string, object>) engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 10 });
        var map = result["map"].Should()
            .BeAssignableTo<List<KeyValuePair<object, object>>>().Which;
        var set = result["set"].Should().BeAssignableTo<object[]>().Which;

        map.Should().HaveCount(2);
        map[0].Key.Should().Be("a");
        map[1].Value.Should().BeAssignableTo<IDictionary<string, object>>();
        set.Should().Equal("x", "y");
    }

    [Test]
    public void CyclesAreRejected()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("var value = {}; value.self = value; value");

        Invoking(() => engine.ConvertResult(value, ResultLimits.Conservative))
            .Should().ThrowExactly<JavaScriptException>()
            .WithMessage("*Cyclic reference detected*");
    }

    [Test]
    public void ProxyKeysAreCountedBeforeProxyGetsRun()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            globalThis.gets = 0;
            new Proxy({ a: 1, b: 2, c: 3 }, {
                get(target, key, receiver) {
                    gets++;
                    return Reflect.get(target, key, receiver);
                }
            })
            """);

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 2 }),
            ResultLimit.PropertyCount,
            maximum: 2,
            observed: 3);
        engine.GetValue("gets").AsNumber().Should().Be(0);
    }

    [Test]
    public void ProxiedArraysPreserveArrayOutputAndRunGetTraps()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            globalThis.gets = 0;
            new Proxy([1, 2], {
                get(target, key, receiver) {
                    gets++;
                    return Reflect.get(target, key, receiver);
                }
            })
            """);

        engine.ConvertResult(value, new ResultLimits { MaxDepth = 1, MaxPropertyCount = 2 })
            .Should().BeEquivalentTo(new object[] { 1d, 2d });
        engine.GetValue("gets").AsNumber().Should().Be(3, "length and both elements are read through the proxy");
    }

    /// <summary>
    /// A proxied array's length goes up to 2^53 - 1. It was cut to 32 bits before it was counted, so 2^32 passed every
    /// limit and reached the host as an empty array (sebastienros/jint#4988).
    /// </summary>
    [TestCase("4294967296", 4294967296)]
    [TestCase("4294967297", 4294967297)]
    [TestCase("Infinity", 9007199254740991)]
    public void AProxiedArrayTooLongForTheHostIsRejectedByItsWholeLength(string length, long observed)
    {
        using var engine = new Engine();
        var value = engine.Evaluate($$"""
            new Proxy([], {
                get(target, key) {
                    if (key === 'length') return {{length}};
                    throw 'read ' + String(key);
                }
            })
            """);

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 2 }),
            ResultLimit.PropertyCount,
            maximum: 2,
            observed: observed);

        // No configured limit: the longest CLR array is one.
        AssertLimit(
            () => engine.ConvertResult(value),
            ResultLimit.PropertyCount,
            maximum: 0x7FFFFFC7,
            observed: observed);
    }

    [Test]
    public void GetterExecutionUsesEngineConstraints()
    {
        using var engine = new Engine(options => options.LimitStatements(100));
        var value = engine.Evaluate("({ get value() { while (true) {} } })");

        Invoking(() => engine.ConvertResult(value, ResultLimits.Conservative))
            .Should().ThrowExactly<StatementsCountOverflowException>();
    }

    [Test]
    public void ConstraintCadenceSpansManySmallContainers()
    {
        var constraint = new ArmedConstraint();
        using var engine = new Engine(new Options().AddConstraint(constraint));
        var value = engine.Evaluate("""
            var node = { value: 0 };
            for (var i = 0; i < 14; i++) {
                node = { left: node, right: node };
            }
            node;
            """);
        constraint.Armed = true;

        Invoking(() => engine.ConvertResult(
                value,
                new ResultLimits { MaxDepth = 20, MaxPropertyCount = 100_000 }))
            .Should().ThrowExactly<InvalidOperationException>()
            .WithMessage("conversion constraint checked");
    }

    [Test]
    public void PropertyCountBoundsRepeatedSharedReferences()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            var leaf = { value: 1 };
            ({ first: leaf, second: leaf });
            """);

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 3 }),
            ResultLimit.PropertyCount,
            maximum: 3,
            observed: 4);
    }

    [Test]
    public void HostWrappersReturnTheirExistingTargetWithoutWalkingIt()
    {
        using var engine = new Engine();
        var target = new HostPayload { Value = "unbounded host-owned value" };
        var wrapper = ObjectWrapper.Create(engine, target);

        engine.ConvertResult(wrapper, new ResultLimits { MaxDepth = 0, MaxPropertyCount = 0 })
            .Should().BeSameAs(target);
    }

    [Test]
    public void JavaScriptErrorRenderingCanBeBounded()
    {
        using var engine = new Engine();
        var exception = Invoking(() => engine.Evaluate("throw new Error('1234')"))
            .Should().ThrowExactly<JavaScriptException>().Which;

        AssertLimit(
            () => exception.GetJavaScriptErrorString(new ResultLimits { MaxStringLength = 3 }),
            ResultLimit.StringLength,
            maximum: 3,
            observed: 4);
    }

    [Test]
    public void JavaScriptErrorStackAccessUsesEngineConstraints()
    {
        using var engine = new Engine(options => options.LimitStatements(100));
        var error = engine.Evaluate("""
            var error = new Error("x");
            Object.defineProperty(error, "stack", { get() { while (true) {} } });
            error;
            """);
        var exception = new JavaScriptException(error);

        Invoking(() => exception.GetJavaScriptErrorString(ResultLimits.Conservative))
            .Should().ThrowExactly<StatementsCountOverflowException>();
    }

    [Test]
    public async Task PublicResultBoundariesRejectConcurrentUseAndRecover()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var engine = new Engine();
        var value = engine.Evaluate("({ value: 42 })");
        var serializer = new JsonSerializer(engine);
        var exception = new JavaScriptException(engine.Evaluate("new Error('failure')"));
        engine.SetValue("block", new Action(() =>
        {
            entered.Set();
            release.Wait();
        }));
        // A dedicated thread rather than Task.Run: the script blocks until this test releases it, and the
        // test blocks until the script has entered, so putting either on the thread pool makes the pool's
        // injection rate part of the outcome. See DedicatedThread.RunAsync.
        var running = DedicatedThread.RunAsync(() => engine.Execute("block()"));

        entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        try
        {
            Invoking(() => engine.ConvertResult(value))
                .Should().Throw<InvalidOperationException>()
                .WithMessage(ConcurrentUseMessage);
            Invoking(() => serializer.Serialize(value))
                .Should().Throw<InvalidOperationException>()
                .WithMessage(ConcurrentUseMessage);
            Invoking(() => exception.GetJavaScriptErrorString(ResultLimits.Conservative))
                .Should().Throw<InvalidOperationException>()
                .WithMessage(ConcurrentUseMessage);
        }
        finally
        {
            release.Set();
        }

        await running;
        engine.ConvertResult(value).Should().NotBeNull();
        serializer.Serialize(value).AsString().Should().Be("""{"value":42}""");
    }

    [Test]
    public void ConversionAndSerializationAllowSameOwnerCallbackReentry()
    {
        using var engine = new Engine();
        engine.SetValue("reenter", new Func<int>(() => (int) engine.Evaluate("40 + 2").AsNumber()));
        var value = engine.Evaluate("""
            new Proxy({}, {
                ownKeys() { return ["value"]; },
                getOwnPropertyDescriptor() { return { enumerable: true, configurable: true }; },
                get() { return reenter(); }
            })
            """);

        var converted = (Dictionary<string, object>) engine.ConvertResult(value);
        converted["value"].Should().Be(42d);
        new JsonSerializer(engine).Serialize(value).AsString().Should().Be("""{"value":42}""");
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Evaluating a script and converting its result are two separate top-level entries, and the engine
    /// rewinds every ordinary constraint at each of those boundaries. This one declines, so what the
    /// evaluation entry left of the operation's budget is what the conversion entry gets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The row drives the constraint's own clock, which is what lets it assert the thing it means rather
    /// than a one-sided approximation of it. It used to spend the budget with <c>Thread.Sleep</c> and could
    /// therefore make only two claims — "the evaluation did not throw" (skipped when a stalled runner made
    /// it throw anyway) and "the conversion did throw" — because how much of a wall-clock budget an entry
    /// consumes is a fact about the machine. That is exactly how it failed a macOS leg of a workers-only
    /// change (#3221), and #3232 is the issue that removed the limitation.
    /// </para>
    /// <para>
    /// Everything except the clock is the shipped path: a real <see cref="OperationDeadlineConstraint"/>
    /// registered on a real <see cref="Engine"/>, the engine's own per-entry reset running at both
    /// boundaries, and the constraint's own <c>Check</c> — reached from the interpreter's amortized lane
    /// inside the getter — deciding to throw. The budget is now straddled to the tick: one tick short of it
    /// a fresh entry still completes, and the tick that exhausts it fails the next one. Neither half was
    /// expressible before.
    /// </para>
    /// </remarks>
    [Test]
    public void OperationDeadlineSpansEvaluationAndConversion()
    {
        var clock = new ManualClock();
        var deadline = new OperationDeadlineConstraint(clock);
        using var engine = new Engine(options => options.AddConstraint(deadline));

        // Warm parsing, the getter's call path and ConvertResult. Nothing depends on it any more — the
        // clock does not move on its own — but it keeps the row's shape comparable with the downlevel leg.
        engine.ConvertResult(engine.Evaluate(CheckedEvaluationSource));

        deadline.Begin(OperationBudget);
        try
        {
            // No time has passed, so this entry provably runs inside the budget rather than probably.
            var value = engine.Evaluate(CheckedEvaluationSource);

            // One tick short of the budget: the entry boundary in between refunded nothing, and there is
            // still something left, so a fresh top-level entry completes.
            clock.Advance(OperationBudget - OneClockTick);
            engine.ConvertResult(value).Should().NotBeNull(
                "the operation still has a tick of its budget left");

            // ...and the single tick that exhausts it fails the very next one. The conversion is a fresh
            // top-level entry, and the engine's per-entry reset must not refund it the operation's budget.
            clock.Advance(OneClockTick);
            Invoking(() => engine.ConvertResult(value))
                .Should().ThrowExactly<TimeoutException>();
        }
        finally
        {
            deadline.End();
        }

        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }
#else
    [Test]
    public void OperationDeadlineSpansEvaluationAndConversion()
    {
        // Evaluating a script and converting its result are two separate top-level entries, and the
        // engine rewinds every ordinary constraint at each of those boundaries. This one declines, so
        // what the evaluation entry left of the operation's budget is what the conversion entry gets —
        // here, nothing.
        //
        // This is the leg without TimeProvider, so the budget is spent on the host's own clock rather
        // than by a pause inside the script, and that is the whole point of the shape. A script pause
        // long enough to exhaust the budget would fail the entry that ran it, so exhausting it from
        // inside the engine means splitting the budget into slices and requiring the evaluation to fit
        // in one — which is a claim about the runner, and is exactly how this row failed a macOS leg of
        // a workers-only change (#3221). The budget is wall clock from Begin, host time counts against
        // it just as engine time does, and Thread.Sleep only ever overshoots: no machine is slow enough
        // to leave time on it. The net8.0-and-later leg above drives the clock instead and needs none
        // of this.
        var deadline = new OperationDeadlineConstraint();
        using var engine = new Engine(options => options.AddConstraint(deadline));

        // Warm parsing, the getter's call path and ConvertResult before the clock starts.
        engine.ConvertResult(engine.Evaluate(CheckedEvaluationSource));

        var stopwatch = Stopwatch.StartNew();
        deadline.Begin(OperationBudget);
        try
        {
            JsValue value = null;
            var evaluationFailure = Caught.Exception(() => value = engine.Evaluate(CheckedEvaluationSource));

            // A stall long enough to fail this entry is the runner's doing, and failing it is what the
            // engine promises, but it leaves the run with nothing to say about the conversion. A budget
            // armed in the past fails the same entry with the stopwatch reading nearly zero, and that is
            // a defect — hence the elapsed-time condition rather than a bare "did it throw", and hence
            // the assertion that follows for every other failure.
            if (evaluationFailure is TimeoutException && stopwatch.Elapsed >= OperationBudget - AttributionSlack)
            {
                Assert.Ignore("the runner stalled the evaluation entry past the whole operation budget");
            }
            evaluationFailure.Should().BeNull("the evaluation entry runs inside a budget it cannot have spent");

            Thread.Sleep(OperationBudget + BudgetOverspend);

            Invoking(() => engine.ConvertResult(value))
                .Should().ThrowExactly<TimeoutException>(
                    "the conversion is a fresh top-level entry, and the engine's per-entry reset must not "
                    + "refund it the operation's budget");
        }
        finally
        {
            deadline.End();
        }

        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }
#endif

    [Test]
    public void ExplicitMemoryOperationSpansEvaluationAndConversion()
    {
        const int allocationSize = 2_000_000;
        var allocations = new List<byte[]>();
        using var engine = new Engine(options => options.LimitMemory(3_500_000));
        engine.SetValue("allocate", new Action(() => allocations.Add(new byte[allocationSize])));
        var memory = engine.Constraints.Find<MemoryLimitConstraint>()!;

        memory.Begin();
        try
        {
            var value = engine.Evaluate("allocate(); ({ get value() { allocate(); return 42; } })");

            Invoking(() => engine.ConvertResult(value))
                .Should().ThrowExactly<MemoryLimitExceededException>();
        }
        finally
        {
            memory.End();
        }

        engine.ConvertResult(engine.Evaluate("({ value: 42 })")).Should().NotBeNull();
    }

    [Test]
    public void ModuleNamespaceCanBeConvertedUnderResultLimits()
    {
        using var engine = new Engine();
        engine.Modules.Add("result", "export const answer = 42; export const nested = { ok: true };");

        var module = engine.Modules.Import("result");
        var converted = (Dictionary<string, object>) engine.ConvertResult(
            module,
            new ResultLimits { MaxDepth = 2, MaxPropertyCount = 4 });

        converted["answer"].Should().Be(42d);
        converted["nested"].Should().BeAssignableTo<IDictionary<string, object>>();
    }

    [Test]
    public void FailedConversionReleasesStateForRetry()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ a: 1, b: 2 })");

        AssertLimit(
            () => engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 1 }),
            ResultLimit.PropertyCount,
            maximum: 1,
            observed: 2);

        engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 2 }).Should().NotBeNull();
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    [Test]
    public void ResultLimitFromClrCallbackRemainsFatalWhenClrExceptionsAreCatchable()
    {
        using var engine = new Engine(options => options.CatchClrExceptions());
        var value = engine.Evaluate("[1, 2]");
        engine.SetValue("convert", new Action(() =>
            engine.ConvertResult(value, new ResultLimits { MaxPropertyCount = 1 })));

        Invoking(() => engine.Evaluate("""
            try {
                convert();
            } catch {
                globalThis.caught = true;
            }
            """))
            .Should().ThrowExactly<ResultLimitExceededException>();
        engine.GetValue("caught").Should().BeUndefined();
    }

    /// <summary>
    /// The limits a serializer is constructed with bound every one of its four overloads, and they replace
    /// the engine's own configured limits rather than being merged with them.
    /// </summary>
    [Test]
    public void ASerializerConstructedWithLimitsAppliesThemToEveryOverload()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ a: { b: 'text' } })");
        var bounded = new JsonSerializer(engine, new ResultLimits { MaxDepth = 1 });

        AssertLimit(() => bounded.Serialize(value), ResultLimit.Depth, maximum: 1, observed: 2);
        AssertLimit(
            () => bounded.Serialize(value, JsValue.Undefined, JsValue.Undefined),
            ResultLimit.Depth,
            maximum: 1,
            observed: 2);
        AssertLimit(
            () => bounded.Serialize(value, new CountingBufferWriter()),
            ResultLimit.Depth,
            maximum: 1,
            observed: 2);
        AssertLimit(
            () => bounded.Serialize(value, JsValue.Undefined, JsValue.Undefined, new CountingBufferWriter()),
            ResultLimit.Depth,
            maximum: 1,
            observed: 2);

        // The engine itself is unlimited, and a serializer that was not given limits still reads it.
        engine.Options.ResultLimits.Should().BeSameAs(ResultLimits.Unlimited);
        new JsonSerializer(engine).Serialize(value).AsString().Should().Be("""{"a":{"b":"text"}}""");
    }

    /// <summary>
    /// The engine's configured limits are what the one-argument constructor takes, and they keep applying
    /// to an instance a host holds across calls.
    /// </summary>
    [Test]
    public void ASerializerWithoutExplicitLimitsTakesTheEnginesOwn()
    {
        using var engine = new Engine(options => options.ResultLimits = new ResultLimits { MaxDepth = 1 });
        var serializer = new JsonSerializer(engine);

        serializer.Serialize(engine.Evaluate("({ a: 1 })")).AsString().Should().Be("""{"a":1}""");
        AssertLimit(
            () => serializer.Serialize(engine.Evaluate("({ a: { b: 1 } })")),
            ResultLimit.Depth,
            maximum: 1,
            observed: 2);
    }

    /// <summary>
    /// A preset is something to adjust: <c>with</c> keeps every dimension it does not name.
    /// </summary>
    [Test]
    public void AResultLimitsPresetSurvivesBeingAdjusted()
    {
        var tightened = ResultLimits.Conservative with { MaxStringLength = 4 };

        tightened.MaxStringLength.Should().Be(4);
        tightened.MaxDepth.Should().Be(ResultLimits.Conservative.MaxDepth);
        tightened.MaxPropertyCount.Should().Be(ResultLimits.Conservative.MaxPropertyCount);
        tightened.MaxOutputCharacters.Should().Be(ResultLimits.Conservative.MaxOutputCharacters);
        tightened.MaxOutputBytes.Should().Be(ResultLimits.Conservative.MaxOutputBytes);
        ResultLimits.Conservative.MaxStringLength.Should().Be(1_000_000);

        using var engine = new Engine();
        AssertLimit(
            () => new JsonSerializer(engine, tightened).Serialize(new JsString("12345")),
            ResultLimit.StringLength,
            maximum: 4,
            observed: 5);
    }

    /// <summary>
    /// Validation lives on the property, so it runs for a dimension a <c>with</c> expression changes.
    /// </summary>
    [Test]
    public void AnAdjustedPresetIsStillValidated()
    {
        Invoking(() => ResultLimits.Conservative with { MaxDepth = -1 })
            .Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName(nameof(ResultLimits.MaxDepth));
    }

    private sealed class CountingBufferWriter : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[64];

        public int WrittenCount { get; private set; }

        public void Advance(int count) => WrittenCount += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer.AsMemory(Prepare(sizeHint));

        public Span<byte> GetSpan(int sizeHint = 0) => _buffer.AsSpan(Prepare(sizeHint));

        private int Prepare(int sizeHint)
        {
            var required = WrittenCount + System.Math.Max(sizeHint, 1);
            if (required > _buffer.Length)
            {
                Array.Resize(ref _buffer, System.Math.Max(required, _buffer.Length * 2));
            }

            return WrittenCount;
        }
    }

    private static void AssertLimit(
        Action action,
        ResultLimit limit,
        long maximum,
        long observed)
    {
        var exception = Invoking(action).Should().ThrowExactly<ResultLimitExceededException>().Which;
        exception.Limit.Should().Be(limit);
        exception.Maximum.Should().Be(maximum);
        exception.Observed.Should().Be(observed);
    }

    private sealed class HostPayload
    {
        public string Value { get; set; } = "";
    }

    private sealed class ArmedConstraint : Constraint
    {
        public bool Armed { get; set; }

        public override void Check()
        {
            if (Armed)
            {
                throw new InvalidOperationException("conversion constraint checked");
            }
        }

        public override void Reset()
        {
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// A clock the test moves itself, so that "the operation's budget elapsed" is something the row states
    /// rather than something it waits for. Reports <see cref="TimeSpan.TicksPerSecond"/> so that a tick of
    /// this clock and a tick of a <see cref="TimeSpan"/> are the same unit.
    /// </summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        internal void Advance(TimeSpan amount) => _timestamp += amount.Ticks;
    }
#endif
}
