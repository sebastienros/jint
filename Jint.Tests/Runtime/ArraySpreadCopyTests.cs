#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A spread copies the elements of an array up to its first hole in one pass. Everything that its iterator would show a
/// script stays (https://tc39.es/ecma262/#sec-runtime-semantics-arrayaccumulation,
/// https://tc39.es/ecma262/#sec-runtime-semantics-argumentlistevaluation).
/// </summary>
public class ArraySpreadCopyTests
{
    private const string Harness = """
        function collect() { return Array.prototype.slice.call(arguments); }
        function show(list) { return list.length + ':' + Array.from(list, String).join(); }
        const a = [1, 2, 3];
        """;

    /// <summary>
    /// An array of 1,000 elements takes 8,000 bytes. A list that grew to it and was copied took three times as much.
    /// </summary>
    [TestCase("[...big]")]
    [TestCase("[...big, 1]")]
    [TestCase("[0, ...big]")]
    [TestCase("[0, ...big, 1, 2]")]
    [TestCase("empty(...big)")]
    [TestCase("empty(0, ...big, 1)")]
    [TestCase("empty([...big])")]
    public void AnArrayThatIsSpreadOnceIsCopiedOnce(string expression)
    {
        var engine = new Engine();
        engine.Execute("const big = Array.from({ length: 1000 }, (_, i) => i); function empty() { }");
        var run = engine.Evaluate($"(function () {{ for (let i = 0; i < 100; i++) {{ {expression}; }} }})");
        engine.Call(run);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(run);
        ((GC.GetAllocatedBytesForCurrentThread() - before) / 100).Should().BeLessThan(12_000);
    }

    [TestCase("[...a]", "3:1,2,3")]
    [TestCase("[...a, 4]", "4:1,2,3,4")]
    [TestCase("[0, ...a]", "4:0,1,2,3")]
    [TestCase("[...a, ...a, ...a]", "9:1,2,3,1,2,3,1,2,3")]
    [TestCase("[...a, ...[], ...new Set(a), 4]", "7:1,2,3,1,2,3,4")]
    [TestCase("[...[], ...[]]", "0:")]
    [TestCase("[, ...a, , ]", "5:undefined,1,2,3,undefined")]
    [TestCase("[...[1, , 3]]", "3:1,undefined,3")]
    [TestCase("[...[, 2], 3]", "3:undefined,2,3")]
    [TestCase("[...Object.assign([1, 2], { length: 4 }), 5]", "5:1,2,undefined,undefined,5")]
    [TestCase("collect(...a, 4)", "4:1,2,3,4")]
    [TestCase("collect(0, ...a, ...a, 4)", "8:0,1,2,3,1,2,3,4")]
    [TestCase("collect([...a], ...[, 2])", "3:1,2,3,undefined,2")]
    [TestCase("[...a, a.push(1)]", "4:1,2,3,4")]
    [TestCase("[...a, a.push(1), ...a]", "8:1,2,3,4,1,2,3,1")]
    [TestCase("collect(...a, a.pop())", "4:1,2,3,3")]
    [TestCase("collect(...a, a.pop(), ...a)", "6:1,2,3,3,1,2")]
    [TestCase("(() => { const b = [1, 2, 3, 4]; b.length = 2; b.push(5); b.pop(); return [...b]; })()", "2:1,2")]
    [TestCase("(() => { const b = [1, 2]; b[100000] = 9; b.length = 3; return [...b, 4]; })()", "4:1,2,undefined,4")]
    public void TheValuesArrive(string expression, string expected)
    {
        Evaluate($"show({expression})").Should().Be(expected);

        // The literal is an array of its own, so this spreads the same values into an argument list.
        Evaluate($"show(collect(...{expression}))").Should().Be(expected);

        static string Evaluate(string script)
        {
            var engine = new Engine();
            engine.Execute(Harness);
            return engine.Evaluate(script).AsString();
        }
    }

    /// <summary>
    /// The list may be the store of the new array, which must not be the store of another one.
    /// </summary>
    [Test]
    public void TheCopyIsIndependent()
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.Evaluate("""
            const b = [...a], c = [...a];
            b[0] = 'b'; b.push(4); a[1] = 'a'; delete c[2];
            function keep(...rest) { arguments[0] = 'x'; rest[1] = 'y'; return [show(arguments), show(rest)]; }
            [show(a), show(b), show(c), ...keep(...a), show(a)].join('|')
            """).AsString().Should().Be("3:1,a,3|4:b,2,3,4|3:1,2,undefined|3:x,a,3|3:1,y,3|3:1,a,3");
    }

    [Test]
    public void AHoleIsReadFromThePrototype()
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.Evaluate("""
            Object.defineProperty(Array.prototype, 1, { get() { log++; return 'p' + this.length; }, configurable: true });
            let log = 0;
            [show([...[1, , 3], 4]), show(collect(...[1, , 3])), show([...a]), log].join('|')
            """).AsString().Should().Be("4:1,p3,3,4|3:1,p3,3|3:1,2,3|2");
    }

    [TestCase("Array.prototype[Symbol.iterator] = function* () { yield 'r'; };", "1:r")]
    [TestCase("a[Symbol.iterator] = function* () { yield 'r'; };", "1:r")]
    [TestCase("Object.getPrototypeOf([].values()).next = function () { return { done: n++ > 0, value: 'r' }; };", "1:r")]
    [TestCase("Object.setPrototypeOf(a, { __proto__: Array.prototype, *[Symbol.iterator]() { yield 'r'; } });", "1:r")]
    public void AReplacedIteratorIsUsed(string setup, string expected)
    {
        foreach (var expression in new[] { "[...a]", "collect(...a)" })
        {
            var engine = new Engine();
            engine.Execute(Harness);
            engine.Execute($"let n = 0; {setup} const result = {expression};");
            engine.Evaluate("result.length + ':' + result[0]").AsString().Should().Be(expected);
        }
    }

    [Test]
    public void ASubclassIsSpreadByItsIterator()
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.Evaluate("""
            class Plain extends Array { }
            class Own extends Array { *[Symbol.iterator]() { yield 'own'; } }
            const copy = [...Plain.from(a)];
            [show(copy), copy.constructor === Array, show([...Own.from(a)]), show(collect(...Own.from(a)))].join('|')
            """).AsString().Should().Be("3:1,2,3|true|1:own|1:own");
    }

    /// <summary>
    /// A C# <c>null</c> of the host is a hole in the store of an array. It reads as <c>undefined</c>, and what follows it is
    /// not lost, also for the arguments that a constructor nobody wrote hands on. Its body, which spreads them, runs only
    /// with a debugger or coverage.
    /// </summary>
    [TestCase("show([...[1, hostNull(), 3]])")]
    [TestCase("show(collect(...[1, hostNull(), 3]))")]
    [TestCase("show(new Derived(1, hostNull(), 3).list)")]
    public void ANullOfTheHostIsUndefined(string expression)
    {
        ANullOfTheHostIsUndefined(expression, new Engine());
        ANullOfTheHostIsUndefined(expression, new Engine(static options => options.Debugger.Enabled = true));
        ANullOfTheHostIsUndefined(expression, new Engine(static options => options.Coverage.Enabled = true));
    }

    private static void ANullOfTheHostIsUndefined(string expression, Engine engine)
    {
        engine.Execute(Harness);
        engine.SetValue("hostNull", new ClrFunction(engine, "hostNull", static (_, _) => null!));
        engine.Execute("class Base { constructor(...list) { this.list = list; } } class Derived extends Base { }");

        engine.Evaluate(expression).AsString().Should().Be("3:1,undefined,3");
    }

    /// <summary>The size is checked before anything is copied.</summary>
    [TestCase("[...big]")]
    [TestCase("[0, ...big]")]
    [TestCase("collect(...big)")]
    public void AnArrayPastTheLimitIsNotCopied(string expression)
    {
        var engine = new Engine(options => options.Constraints.MaxArraySize = 100_000);
        engine.Execute(Harness);
        var big = new JsArray(engine, Enumerable.Repeat((JsValue) 1, 200_000).ToArray());
        engine.SetValue("big", big);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Invoking(() => engine.Evaluate(expression)).Should().ThrowExactly<MemoryLimitExceededException>();
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1_000_000);
    }
}
