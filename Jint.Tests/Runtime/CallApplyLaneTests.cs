#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>call</c>, <c>apply</c> and <c>Reflect.apply</c> hand up to four arguments to a script function without an array. An
/// engine in debug mode always makes the array, so each script runs on both kinds of engine, and the two must agree.
/// </summary>
[NonParallelizable] // counts allocated bytes after forced collections
public class CallApplyLaneTests
{
    private const string Setup = """
        'use strict';
        function show(a, b, c, d) { return [this === undefined ? 'u' : this, a, b, c, d].map(String).join(); }
        function rest(a, ...more) { return a + '|' + more.join(); }
        function defaults(a, b = a + 1) { return a + ',' + b; }
        function count() { return arguments.length + ':' + Array.from(arguments).join(); }
        const sloppy = new Function('a', 'b', 'return (this === globalThis) + "," + typeof this + "," + a + "," + b;');
        function frames(a) { return new Error('x').stack.split('\n').map(l => l.trim().split(' ')[1]).join('>') + a; }
        function third(a, b, c) { return c; }
        var log = [];
        """;

    private static string Run(string script, bool array, Action<Options>? configure = null)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = array;
            configure?.Invoke(options);
        });
        engine.Execute(Setup);
        try
        {
            return engine.Evaluate(script).ToString();
        }
        catch (JavaScriptException e)
        {
            return "threw " + e.Error.Get("name") + ": " + e.Message;
        }
    }

    private static void ShouldBeOnBothPaths(string script, string expected)
    {
        Run(script, array: true).Should().Be(expected);
        Run(script, array: false).Should().Be(expected);
    }

    [TestCase("show.call()", "u,undefined,undefined,undefined,undefined")]
    [TestCase("show.call(7)", "7,undefined,undefined,undefined,undefined")]
    [TestCase("show.call(7, 1)", "7,1,undefined,undefined,undefined")]
    [TestCase("show.call(7, 1, 2, 3, 4)", "7,1,2,3,4")]
    [TestCase("show.call(7, 1, 2, 3, 4, 5)", "7,1,2,3,4")]
    [TestCase("sloppy.call(null, 1)", "true,object,1,undefined")]
    [TestCase("sloppy.call(5, 1, 2)", "false,object,1,2")]
    [TestCase("rest.call(null, 1, 2, 3)", "1|2,3")]
    [TestCase("defaults.call(null, 1)", "1,2")]
    [TestCase("count.call(null, 1, 2, 3)", "3:1,2,3")]
    [TestCase("show.call.call(show, 7, 1)", "7,1,undefined,undefined,undefined")]
    [TestCase("show.bind(8, 1).call(7, 2)", "8,1,2,undefined,undefined")]
    [TestCase("new Proxy(show, {}).call(7, 1)", "7,1,undefined,undefined,undefined")]
    [TestCase("new Proxy(show, { apply(t, s, l) { return 'trap' + s + l.length; } }).call(7, 1)", "trap71")]
    [TestCase("(class A { }).call(null)", "threw TypeError: Class constructor A cannot be invoked without 'new'")]
    [TestCase("Math.max.call(null, 1, 2)", "2")]
    public void CallHandsItsArgumentsOn(string script, string expected) => ShouldBeOnBothPaths(script, expected);

    [TestCase("apply(7)", "7,undefined,undefined,undefined,undefined")]
    [TestCase("apply(7, [])", "7,undefined,undefined,undefined,undefined")]
    [TestCase("apply(7, [1, 2])", "7,1,2,undefined,undefined")]
    [TestCase("apply(7, [1, 2, 3, 4])", "7,1,2,3,4")]
    [TestCase("apply(7, [1, 2, 3, 4, 5])", "7,1,2,3,4")]
    [TestCase("apply(7, { length: 2, 0: 1, 1: 2 })", "7,1,2,undefined,undefined")]
    [TestCase("apply(7, [1, , 3])", "7,1,undefined,3,undefined")]
    [TestCase("apply(7, new Uint8Array([1, 2]))", "7,1,2,undefined,undefined")]
    [TestCase("apply(7, new Proxy([1, 2], {}))", "7,1,2,undefined,undefined")]
    [TestCase("apply(7, 'ab')", "threw TypeError: CreateListFromArrayLike called on non-object")]
    public void ApplyHandsTheElementsOn(string call, string expected) => ShouldBeOnBothPaths("show." + call, expected);

    [TestCase("Object.defineProperty([1, 2], '0', { get() { log.push('get'); return 9; } })", "7,9,2,undefined,undefined get")]
    [TestCase("(Array.prototype[1] = 'inherited', [1, , 3])", "7,1,inherited,3,undefined ")]
    [TestCase("(() => { const a = [1, 2, 3]; a.length = 1; return a; })()", "7,1,undefined,undefined,undefined ")]
    [TestCase("(() => { const a = [1]; a.length = 2; return a; })()", "7,1,undefined,undefined,undefined ")]
    [TestCase("Object.setPrototypeOf([1, 2], null)", "7,1,2,undefined,undefined ")]
    public void AnArrayThatIsNotPlainIsReadAsBefore(string array, string expected)
    {
        ShouldBeOnBothPaths($"show.apply(7, {array}) + ' ' + log.join()", expected);
        ShouldBeOnBothPaths($"Reflect.apply(show, 7, {array}) + ' ' + log.join()", expected);
    }

    // The sloppy functions have a mapped arguments object.
    [TestCase("new Function('a', 'b', 'a = 9; return show.apply(7, arguments);')(1, 2)", "7,9,2,undefined,undefined")]
    [TestCase("new Function('a', 'a', 'a = 9; return show.apply(7, arguments);')(1, 2)", "7,1,9,undefined,undefined")]
    [TestCase("new Function('a', 'arguments[0] = 8; return show.apply(7, arguments);')(1, 2)", "7,8,2,undefined,undefined")]
    [TestCase("new Function('a', 'arguments.length = 1; return show.apply(7, arguments);')(1, 2)", "7,1,undefined,undefined,undefined")]
    [TestCase("new Function('a', 'delete arguments[0]; return show.apply(7, arguments);')(1, 2)", "7,undefined,2,undefined,undefined")]
    [TestCase("new Function('return arguments;')(1, 2)", "7,1,2,undefined,undefined", true)]
    [TestCase("(function (a, b) { 'use strict'; a = 9; return show.apply(7, arguments); })(1, 2)", "7,1,2,undefined,undefined")]
    [TestCase("(function () { return show.apply(7, arguments); })(1, 2, 3, 4, 5)", "7,1,2,3,4")]
    public void AnArgumentsObjectIsReadAsBefore(string script, string expected, bool returnsList = false)
        => ShouldBeOnBothPaths(returnsList ? $"show.apply(7, {script})" : script, expected);

    // An arguments object that was empty when its function was called, and did not stay so.
    [TestCase("", "7,undefined,undefined,undefined,undefined ")]
    [TestCase("Array.prototype.push.call(a, 5);", "7,5,undefined,undefined,undefined ")]
    [TestCase("a.length = 2; a[0] = 1;", "7,1,undefined,undefined,undefined ")]
    [TestCase("a[0] = 1;", "7,undefined,undefined,undefined,undefined ")]
    [TestCase("a[0] = 1; Object.defineProperty(a, 'length', { get() { log.push('get'); return 1; } });", "7,1,undefined,undefined,undefined get")]
    [TestCase("a.length = { valueOf() { throw new RangeError('no length'); } };", "threw RangeError: no length")]
    [TestCase("delete a.length; Object.setPrototypeOf(a, { length: 1, 0: 'inherited' });", "7,inherited,undefined,undefined,undefined ")]
    public void AnArgumentsObjectThatStartedEmptyIsReadAsBefore(string change, string expected)
    {
        foreach (var call in new[] { "show.apply(7, a)", "Reflect.apply(show, 7, a)" })
        {
            var body = $"const a = arguments; {change} return {call} + ' ' + log.join();";
            ShouldBeOnBothPaths($"(function () {{ {body} }})()", expected);
            // and sloppy, which Setup is not
            ShouldBeOnBothPaths($"new Function('show', 'log', `return (function () {{ {body} }})();`)(show, log)", expected);
        }
    }

    [TestCase("frames.call(null, 1)")]
    [TestCase("frames.apply(null, [1])")]
    [TestCase("Reflect.apply(frames, null, [1])")]
    public void TheStackTraceIsTheSame(string script)
        => Run(script, array: false).Should().Be(Run(script, array: true)).And.Contain("<anonymous>");

    // No stack holds a million levels, however small the frames of one are.
    [TestCase("(function f(n) { return n === 0 ? 'done' : f.call(null, n - 1); })(1000000)")]
    [TestCase("(function f(n) { return n === 0 ? 'done' : f.apply(null, [n - 1]); })(1000000)")]
    public void ATailCallThroughThemEndsAsBefore(string script)
        => ShouldBeOnBothPaths(script, "threw RangeError: Maximum call stack size exceeded");

    [TestCase("(function f(n) { return n === 0 ? 0 : 1 + f.call(null, n - 1); })(20)")]
    [TestCase("(function f(n) { return n === 0 ? 0 : 1 + f.apply(null, [n - 1]); })(20)")]
    public void TheRecursionLimitCountsTheSame(string script)
    {
        int? FirstLimitThatIsEnough(bool array)
        {
            for (var limit = 0; limit < 60; limit++)
            {
                if (Caught.Exception(() => Run(script, array, o => o.Constraints.MaxRecursionDepth = limit)) is not RecursionDepthOverflowException)
                {
                    return limit;
                }
            }

            return null;
        }

        FirstLimitThatIsEnough(array: false).Should().NotBeNull().And.Be(FirstLimitThatIsEnough(array: true));
    }

    [TestCase("(function () { return third.apply(null, arguments); })(1, 2, 3)")]
    [TestCase("(function () { return Reflect.apply(third, null, arguments); })(1, 2, 3)")]
    public void MaxArraySizeStillRefusesAListThatIsTooLong(string script)
    {
        Run(script, array: false, o => o.Constraints.MaxArraySize = 3).Should().Be("3");
        Caught.Exception(() => Run(script, array: false, o => o.Constraints.MaxArraySize = 2)).Should().BeOfType<MemoryLimitExceededException>();
    }

#if NET
    [TestCase("f.call(null, one, two)")]
    [TestCase("f.apply(null, list)")]
    [TestCase("Reflect.apply(f, null, list)")]
    public void NothingIsAllocatedForTheArguments(string call)
    {
        var engine = new Engine();
        engine.Execute($$"""
            const one = {}, two = {}, list = [one, two];
            function f(a, b) { return b; }
            function run(n) { let i = 0; for (; i < n; i++) { {{call}}; } return i; }
            run(3000);
            """);
        var run = engine.GetValue("run");
        JsValue few = 10, many = 1010;

        Measure(few);
        var allocated = Measure(many) - Measure(few);

        allocated.Should().BeLessThan(1000, "a thousand calls allocate nothing each");

        long Measure(JsValue n)
        {
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Call(run, n).AsNumber().Should().Be(n.AsNumber());
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
#endif
}
