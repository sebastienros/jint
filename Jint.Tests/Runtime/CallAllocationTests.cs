using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

// Forced collections affect the whole process, so run without other fixtures in flight.
[NonParallelizable]
public class CallAllocationTests
{
    [TestCase(0)]
    [TestCase(3)]
    public void WarmEmptyCallDoesNotAllocate(int arity)
    {
        using var engine = new Engine();
        var callable = engine.Evaluate("(function (a, b, c) {})");
        var arguments = new JsValue[arity];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = JsValue.Undefined;
        }
        Action empty = static () => { };
        Action call = () => engine.Call(callable, JsValue.Undefined, arguments);
        Action allocate = static () => GC.KeepAlive(new byte[1024]);

        Measure(empty);
        Measure(call);
        Measure(allocate);
        var baseline = Measure(empty);
        var calls = Measure(call);
        var positive = Measure(allocate);

        baseline.Should().Be(0);
        calls.Should().Be(0);
        positive.Should().BeGreaterThanOrEqualTo(1024 * 1000);
    }

    [Test]
    public void WarmEmptyInvokeDoesNotAllocate()
    {
        using var engine = new Engine();
        var callable = engine.Evaluate("(function () {})");
        Action invoke = () => engine.Invoke(callable);

        Measure(invoke);
        Measure(invoke).Should().Be(0);
    }

    private static long Measure(Action action)
    {
        Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            action();
        }
        Collect();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Collect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
    }

    [Test]
    public void NestedCallPreservesOuterBudgetAndRecoversAfterThrow()
    {
        using var engine = new Engine(options => options.LimitStatements(100));
        var inner = engine.Evaluate("(function () { return 7; })");
        var calls = 0;
        engine.SetValue("reenter", new Action(() =>
        {
            if (++calls > 1000)
            {
                throw new InvalidOperationException("Nested call reset the outer budget");
            }
            engine.Call(inner).Should().Be(7);
        }));
        var outer = engine.Evaluate("(function () { while (true) reenter(); })");

        Invoking(() => engine.Call(outer)).Should().ThrowExactly<StatementsCountOverflowException>();
        calls.Should().BeLessThan(100);
        engine.Call(inner).Should().Be(7);
        Invoking(() => engine.Call(JsValue.Null)).Should().Throw<ArgumentException>();
        engine.Call(inner).Should().Be(7);
    }

    [Test]
    public void InvokeConvertsItsArgumentsInsideTheEntry()
    {
        var entries = new EntryConstraint();
        var converter = new ThrowingConverter(entries);
        using var engine = new Engine(options => options.AddConstraint(entries).AddObjectConverter(converter));
        var callable = engine.Evaluate("(function (a, b) { return this.base + a + b; })");

        engine.Invoke(callable, new Dictionary<string, object> { ["base"] = 10 }, [2, "x"]).Should().Be("12x");
        entries.Resets = 0;
        Invoking(() => engine.Invoke(callable, Guid.Empty)).Should().ThrowExactly<NotSupportedException>();
        converter.ResetsBeforeConversion.Should().Be(1, "the limits start before the arguments are converted");
        engine.Invoke(callable, new Dictionary<string, object> { ["base"] = 1 }, [2, 3]).Should().Be(6);
    }

    /// <summary>Counts the resets: one when an entry begins and one when it ends.</summary>
    private sealed class EntryConstraint : Constraint
    {
        public int Resets { get; set; }

        public override void Check()
        {
        }

        public override void Reset() => Resets++;
    }

    private sealed class ThrowingConverter(EntryConstraint entries) : Jint.Runtime.Interop.ObjectConverter
    {
        public int ResetsBeforeConversion { get; private set; } = -1;

        public override bool TryConvert(Engine engine, object value, out JsValue result)
        {
            result = null;
            if (value is not Guid)
            {
                return false;
            }

            ResetsBeforeConversion = entries.Resets;
            throw new NotSupportedException();
        }
    }

    [Test]
    public void InvokeAndCallDifferAsTheirRemarksSay()
    {
        using var engine = new Engine(options => options.Constraints.MaxRecursionDepth = 0);
        var receiver = engine.Evaluate("(function () { 'use strict'; return this; })");
        engine.Invoke(receiver).IsNull().Should().BeTrue();
        engine.Call(receiver).IsUndefined().Should().BeTrue();

        Invoking(() => engine.Invoke(JsNumber.Create(1))).Should().ThrowExactly<JavaScriptException>();
        Invoking(() => engine.Call(JsNumber.Create(1))).Should().ThrowExactly<ArgumentException>();

        var again = engine.Evaluate("(function f(reenter) { return reenter ? reenter() : 'done'; })");
        engine.Invoke(again, new Func<JsValue>(() => engine.Invoke(again))).Should().Be("done");
        Invoking(() => engine.Invoke(again, new Func<JsValue>(() => engine.Call(again)))).Should().ThrowExactly<RecursionDepthOverflowException>();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CallPreservesReceiverAndArguments(bool strict)
    {
        using var engine = new Engine(options => options.Strict = strict);
        var callable = engine.Evaluate("(function (a, b) { return this.base + a + b; })");
        var receiver = engine.Evaluate("({ base: 10 })");
        JsValue[] arguments = [2, 3];

        engine.Call(callable, receiver, arguments).Should().Be(15);
    }
}
