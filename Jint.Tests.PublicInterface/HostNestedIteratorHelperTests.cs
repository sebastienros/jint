#nullable enable

using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The source of an iterator helper can be another helper, as deep as script likes, and each level is native recursion. No
/// depth may end the process: neither the descent, nor an exception on its way up.
/// </summary>
/// <remarks>
/// A stack overflow would take the test run with it, so no test here gets that far. Each one goes deeper in small steps
/// and fails once the engine works with less stack than the runtime's reserve, which is larger than a step.
/// </remarks>
public class HostNestedIteratorHelperTests
{
    private const int StackSize = 512 * 1024;

    /// <summary>What ends the innermost step.</summary>
    public enum Ending
    {
        Throw,
        HostException,
        StatementLimit,
#if NET8_0_OR_GREATER
        TimeLimit,
#endif
    }

    /// <param name="Name">Shown as the name of the test.</param>
    /// <param name="Wrap">Makes the next level around the one in <c>inner</c>.</param>
    /// <param name="Return">
    /// Whether <c>return()</c> of a helper that has not started reaches the source. Others are open only after a step.
    /// </param>
    public sealed record Helper(string Name, string Wrap, bool Return = true)
    {
        public override string ToString() => Name;
    }

    // Their callbacks are built-in functions, because a script function asks for stack by itself.
    private static readonly Helper[] _syncHelpers =
    [
        new("map", "inner.map(Number)"),
        new("filter", "inner.filter(Object)"),
        new("take", "inner.take(5)"),
        new("drop", "inner.drop(0)"),
        new("drop that skips", "inner.drop(1)"),
        new("chunks", "inner.chunks(1)"),
        new("windows", "inner.windows(1)"),
        new("source of flatMap", "inner.flatMap(Array.of)"),
        new("inner iterator of flatMap", "[inner].values().flatMap(Object)", Return: false),
        new("concat", "Iterator.concat(inner)", Return: false),
        new("zip", "Iterator.zip([inner])"),
        new("zipKeyed", "Iterator.zipKeyed({ inner })"),
    ];

    private static readonly Helper[] _asyncHelpers =
    [
        new("map", "inner.map(Number)"),
        new("filter", "inner.filter(Object)"),
        new("take", "inner.take(5)"),
        new("drop", "inner.drop(1)"),
        new("flatMap", "inner.flatMap(Array.of)"),
    ];

    /// <summary>Built-in methods that call script while they iterate, so that script can recurse through them.</summary>
    private static readonly string[] _consumers =
    [
        "[1].values().forEach(() => f(n - 1))",
        "[1].values().reduce(() => f(n - 1), 0)",
        "[1].values().some(() => f(n - 1))",
        "[1].values().every(() => f(n - 1))",
        "[1].values().find(() => f(n - 1))",
        "[1].values().map(() => f(n - 1)).next()",
        "[1].values().filter(() => f(n - 1)).next()",
        "[1].values().flatMap(() => f(n - 1)).next()",
        "[...iterable(() => f(n - 1))]",
        "new Map(iterable(() => f(n - 1)))",
        "Iterator.concat(iterable(() => f(n - 1))).next()",
        "Iterator.zip([iterable(() => f(n - 1))]).next()",
    ];

    [Test]
    public void AnExceptionPassesTheStepsOfNestedHelpers([ValueSource(nameof(_syncHelpers))] Helper helper, [Values] Ending ending)
        => AnExceptionNeedsNoStackOnItsWay(ending, 100, "next", depth => Nested("Iterator", helper, depth));

    [Test]
    public void AnExceptionPassesTheReturnsOfNestedHelpers([ValueSource(nameof(_syncHelpers))] Helper helper, [Values] Ending ending)
        => AnExceptionNeedsNoStackOnItsWay(ending, 100, "return", depth => Nested("Iterator", helper, depth) + (helper.Return ? "" : Step));

    [Test]
    public void AnExceptionPassesTheStepsOfNestedAsyncHelpers(
        [ValueSource(nameof(_asyncHelpers))] Helper helper,
        [Values] Ending ending,
        [Values("next", "return")] string method)
        => AnExceptionNeedsNoStackOnItsWay(ending, 100, method, depth => Nested("AsyncIterator", helper, depth), isAsync: true);

    [Test]
    public void AnExceptionPassesARecursionThroughTheConsumersOfAnIterator([ValueSource(nameof(_consumers))] string call, [Values] Ending ending)
        => AnExceptionNeedsNoStackOnItsWay(ending, 40, "next", depth => $$"""
            function f(n) { if (n === 0) { stop(); } else { {{call}}; } return true; }
            var outer = { next() { f({{depth}}); } };
            """);

    /// <summary>Makes <c>outer</c>, a number of helpers around a source.</summary>
    private static string Nested(string kind, Helper helper, int depth) => $"var outer = nest({kind}, inner => {helper.Wrap}, {depth});";

    /// <summary>One step of <c>outer</c> that does not end with an exception.</summary>
    private const string Step = "passes = true; outer.next(); passes = false;";

    /// <summary>
    /// Calls a method of <c>outer</c> at growing depth, and looks at the stack in a filter around the call. It runs before
    /// the stack is unwound, so on top of whatever the exception has left there on its way. The call does not come from
    /// script, because a statement would have caught what a <c>throw</c> raised before the filter sees it.
    /// </summary>
    private static void AnExceptionNeedsNoStackOnItsWay(Ending ending, int maxDepth, string method, Func<int, string> script, bool isAsync = false)
    {
        DedicatedThread.Run(() =>
        {
            var engine = CreateEngine(ending);
            for (var depth = 2; depth <= maxDepth; depth += 2)
            {
                var hadHeadroom = false;
                Exception? failure = null;
                engine.Execute(script(depth));
                var outer = engine.GetValue("outer");
                try
                {
                    engine.Invoke(outer.Get(method), outer, []);
                }
                catch (Exception e) when (SeeHeadroom(out hadHeadroom))
                {
                    failure = e;
                }

                if (isAsync && ending == Ending.Throw)
                {
                    // It rejects the promise instead.
                    failure.Should().BeNull();
                    continue;
                }

                failure.Should().BeOfType(ending switch
                {
                    Ending.Throw => typeof(JavaScriptException),
                    Ending.HostException => typeof(InvalidOperationException),
                    Ending.StatementLimit => typeof(StatementsCountOverflowException),
                    _ => typeof(TimeoutException),
                });
                failure!.Message.Should().NotContain("call stack");
                hadHeadroom.Should().BeTrue("the exception at the bottom of {0} levels must not fill the stack on its way up", depth);
            }

            engine.Evaluate("6 * 7").AsNumber().Should().Be(42);
        }, maxStackSize: StackSize);
    }

    private static bool SeeHeadroom(out bool hasHeadroom)
    {
        hasHeadroom = HasHeadroom();
        return true;
    }

    /// <summary>Whether the runtime's reserve is left, without which the engine must not go deeper.</summary>
    private static bool HasHeadroom()
    {
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return true;
        }
        catch (InsufficientExecutionStackException)
        {
            return false;
        }
    }

    [Test]
    public void NestedHelpersEndInARangeError([ValueSource(nameof(_syncHelpers))] Helper helper, [Values("next", "return")] string method)
        => TheDescentEndsInARangeError(helper, "Iterator", method);

    [Test]
    public void NestedAsyncHelpersEndInARangeError([ValueSource(nameof(_asyncHelpers))] Helper helper, [Values("next", "return")] string method)
        => TheDescentEndsInARangeError(helper, "AsyncIterator", method);

    /// <summary>
    /// The innermost source is a host object whose methods are built-in functions, so nothing but the helpers themselves
    /// can ask for more stack.
    /// </summary>
    private static void TheDescentEndsInARangeError(Helper helper, string kind, string method)
    {
        DedicatedThread.Run(() =>
        {
            var engine = CreateEngine(Ending.HostException);
            var source = new WatchingSource(engine);
            engine.SetValue("source", source);
            engine.Execute($$"""
                Object.setPrototypeOf(source, {{kind}}.prototype);
                var error;
                function run(depth) {
                    let outer = source;
                    for (let i = 0; i < depth; i++) { const inner = outer; outer = {{helper.Wrap}}; }
                    try {
                        {{(method == "return" && !helper.Return ? "outer.next();" : "")}}
                        outer.{{method}}()?.then?.(() => { }, e => { error = e; });
                    } catch (e) { error = e; }
                }
                """);

            // The source is one level below the last helper that asked for stack, so it can see a little less than the
            // reserve. The next depth must then end in the error.
            var hadHeadroom = true;
            for (var depth = 10; ; depth += 10)
            {
                source.HadHeadroom = true;
                engine.Invoke("run", depth);
                engine.Tasks.ProcessTasks();
                if (!engine.Evaluate("error").IsUndefined())
                {
                    break;
                }

                (hadHeadroom || source.HadHeadroom).Should().BeTrue("the helpers must not go to {0} levels when the stack does not hold them", depth);
                hadHeadroom = source.HadHeadroom;
                depth.Should().BeLessThan(20_000);
            }

            engine.Evaluate("String(error)").AsString().Should().Be("RangeError: Maximum call stack size exceeded");
            engine.Evaluate("6 * 7").AsNumber().Should().Be(42);
        }, maxStackSize: StackSize);
    }

    /// <summary>Its <c>next()</c> and its <c>return()</c> answer the source itself, a result that is not done.</summary>
    private sealed class WatchingSource(Engine engine) : ObjectInstance(engine)
    {
        internal bool HadHeadroom { get; set; }

        /// <summary>
        /// Read below all helpers: <c>return</c> to close the source, <c>done</c> after a step, and <c>then</c> after one
        /// of an async helper, which reads <c>done</c> in a job of its own.
        /// </summary>
        public override JsValue Get(JsValue property, JsValue receiver)
        {
            switch (property.ToString())
            {
                case "next":
                    return _valueOf;
                case "return":
                    HadHeadroom &= HasHeadroom();
                    return _valueOf;
                case "done":
                    HadHeadroom &= HasHeadroom();
                    return JsBoolean.False;
                case "then":
                    HadHeadroom &= HasHeadroom();
                    return JsValue.Undefined;
                case "value":
                    return JsNumber.Create(1);
                default:
                    return base.Get(property, receiver);
            }
        }

        private readonly JsValue _valueOf = engine.Evaluate("Object.prototype.valueOf");
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// An exception that is thrown again at each level can also copy its stack trace there, which takes memory with the
    /// square of the depth.
    /// </summary>
    [Test]
    public void AnExceptionTakesLittleMemoryOnItsWay(
        [ValueSource(nameof(_syncHelpers))] Helper helper,
        [Values] Ending ending,
        [Values("next", "return")] string method)
    {
        DedicatedThread.Run(() =>
        {
            var engine = CreateEngine(ending, static options => options.Constraints.MaxExecutionStackCount = 10_000);
            engine.Execute(Nested("Iterator", helper, 1000) + (helper.Return || method == "next" ? "" : Step));
            var before = GC.GetAllocatedBytesForCurrentThread();

            Assert.Catch(() => engine.Execute($"outer.{method}();"));

            (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(10_000_000);
        }, maxStackSize: 256 * StackSize);
    }
#endif

    private static Engine CreateEngine(Ending ending, Action<Options>? configure = null)
    {
        var interrupt = new Action(static () => { });
        var engine = new Engine(options =>
        {
            switch (ending)
            {
                case Ending.HostException:
                    interrupt = static () => throw new InvalidOperationException("of the host");
                    break;
                case Ending.StatementLimit:
                    options.LimitStatements(20_000);
                    break;
#if NET8_0_OR_GREATER
                case Ending.TimeLimit:
                    var clock = new ShiftedClock();
                    options.Constraints.TimeProvider = clock;
                    options.LimitExecutionTime(TimeSpan.FromHours(1));
                    interrupt = clock.Shift;
                    break;
#endif
            }

            configure?.Invoke(options);
        });

        engine.SetValue("interrupt", interrupt);
        engine.Execute($$"""
            var passes = false;
            function stop() {
                if (passes) { return; }
                {{(ending == Ending.Throw ? "throw new RangeError('own');" : "interrupt(); for (;;) { }")}}
            }
            const iterable = next => ({ [Symbol.iterator]: () => ({ next }) });
            function nest(kind, wrap, depth) {
                let outer = {
                    __proto__: kind.prototype,
                    next() { stop(); return { value: 1, done: false }; },
                    return() { stop(); return { }; },
                };
                for (let i = 0; i < depth; i++) { outer = wrap(outer); }
                return outer;
            }
            """);
        return engine;
    }

#if NET8_0_OR_GREATER
    private sealed class ShiftedClock : TimeProvider
    {
        private long _shift;

        public override long GetTimestamp() => base.GetTimestamp() + _shift;

        internal void Shift() => _shift += 2 * 3600 * TimestampFrequency;
    }
#endif
}
