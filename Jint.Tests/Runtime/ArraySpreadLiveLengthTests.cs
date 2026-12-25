#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// Spreading an array steps its built-in iterator, and
/// <a href="https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next">%ArrayIteratorPrototype%.next</a> (through
/// <a href="https://tc39.es/ecma262/#sec-createarrayiterator">CreateArrayIterator</a>) reads the array's length again on
/// every step, so an element getter that grows or shrinks the array during the spread changes how many elements come
/// out. Jint walks such an array by index in place of the iterator and read the length once before the walk, so
/// elements a getter added were dropped and elements it removed were produced as <c>undefined</c>, in an array
/// literal and in an argument list alike (sebastienros/jint#4761).
/// <para>
/// <c>new WeakSet(array)</c> had a lane of its own with the same cached length, which also skipped holes (the
/// iterator yields <c>undefined</c> for one, and <a href="https://tc39.es/ecma262/#sec-weakset-iterable">WeakSet</a>'s
/// adder refuses it) and ignored an array's own <c>@@iterator</c>. Every expected value is Node's.
/// </para>
/// </summary>
[Parallelizable(ParallelScope.All)]
public class ArraySpreadLiveLengthTests
{
    private const string Harness = """
        function grow(n) {
            const a = [1, 2];
            Object.defineProperty(a, 0, { get() { a.length = n; return 'x'; }, configurable: true });
            return a;
        }
        function pushy() {
            const a = [1, 2];
            Object.defineProperty(a, 0, { get() { a.push('p'); return 'x'; }, configurable: true });
            return a;
        }
        function late() {
            const a = [1, 2];
            Object.defineProperty(a, 1, { get() { a.push('q'); return 'y'; }, configurable: true });
            return a;
        }
        function collect(...r) { return r; }
        function show(list) { return list.map(String).join(); }
        """;

    private static string Evaluate(string expression)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        return engine.Evaluate(expression).AsString();
    }

    [TestCase("show([...grow(4)])", "x,2,undefined,undefined")]
    [TestCase("show(collect(...grow(4)))", "x,2,undefined,undefined")]
    [TestCase("String(((...r) => r.length)(...grow(4)))", "4")]
    [TestCase("show([...grow(1)])", "x")]
    [TestCase("show(collect(...grow(1)))", "x")]
    [TestCase("show([...pushy()])", "x,2,p")]
    [TestCase("show(collect(...pushy()))", "x,2,p")]
    [TestCase("show([...late()])", "1,y,q")]
    [TestCase("show(collect(...late()))", "1,y,q")]
    [TestCase("show([0, ...grow(4), 9])", "0,x,2,undefined,undefined,9")]
    [TestCase("show(collect(0, ...pushy(), ...grow(1), 9))", "0,x,2,p,x,9")]
    [TestCase("show(new (class { constructor(...r) { this.r = r; } })(...pushy()).r)", "x,2,p")]
    [TestCase("show([...[1, , 3]])", "1,undefined,3")]
    public void ASpreadSeesTheLengthAGetterLeaves(string expression, string expected)
    {
        Evaluate(expression).Should().Be(expected);
    }

    [TestCase("class B { constructor(...r) { this.r = r; } } class D extends B { constructor() { super(...pushy()); } } show(new D().r)", "x,2,p")]
    [TestCase("function* g() { yield [...pushy()]; } show(g().next().value)", "x,2,p")]
    [TestCase("function* g() { yield collect(yield 0, ...grow(1)); } const it = g(); it.next(); show(it.next('r').value)", "r,x")]
    public void ASpreadInAConstructorOrAGeneratorSeesItToo(string script, string expected)
    {
        Evaluate(script).Should().Be(expected);
    }

    [TestCase("[await 0, ...pushy()]", "0,x,2,p")]
    [TestCase("collect(...grow(1), await 0)", "x,0")]
    [TestCase("collect(await 0, ...grow(4))", "0,x,2,undefined,undefined")]
    public void ASpreadInAnAsyncFunctionSeesItToo(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.Execute($$"""
            var result = 'pending';
            (async function () { return show({{expression}}); })().then(v => { result = v; }, e => { result = e.constructor.name; });
            """);

        engine.Evaluate("result").AsString().Should().Be(expected);
    }

    [Test]
    public void AnArrayGrownPastMaxArraySizeDuringASpreadIsRefused()
    {
        var engine = new Engine(options => options.Constraints.MaxArraySize = 8);
        engine.Execute("""
            function big() {
                const a = [1, 2];
                Object.defineProperty(a, 0, { get() { for (let i = 0; i < 20; i++) a.push(i); return 'x'; } });
                return a;
            }
            function collect(...r) { return r.length; }
            """);

        Caught.Exception(() => engine.Evaluate("[...big()].length")).Should().BeOfType<MemoryLimitExceededException>();
        Caught.Exception(() => engine.Evaluate("collect(...big())")).Should().BeOfType<MemoryLimitExceededException>();
    }

    [TestCase("new WeakSet([, {}]); return 'ok';", "TypeError")]
    [TestCase("new WeakSet([{}, 1]); return 'ok';", "TypeError")]
    [TestCase("const a = [{}]; a[Symbol.iterator] = function* () { yield 1; }; new WeakSet(a); return 'ok';", "TypeError")]
    [TestCase("const o1 = {}, o2 = {}; const a = [o1]; Object.defineProperty(a, 0, { get() { a.push(o2); return o1; } }); return new WeakSet(a).has(o2);", "true")]
    [TestCase("const o1 = {}; const a = [o1, 1]; Object.defineProperty(a, 0, { get() { a.length = 1; return o1; } }); return new WeakSet(a).has(o1);", "true")]
    [TestCase("const o1 = {}, o2 = {}; return new WeakSet([o1, o2]).has(o2);", "true")]
    public void AWeakSetBuiltFromAnArrayStepsItsIterator(string body, string expected)
    {
        new Engine().Evaluate($$"""
            (function () {
                try {
                    return String((function () { {{body}} })());
                } catch (e) {
                    return e.constructor.name;
                }
            })()
            """).AsString().Should().Be(expected);
    }

    [Test]
    public void AWeakSetCallsAReturnAddedToTheArrayIteratorPrototypeWhenTheAdderThrows()
    {
        var engine = new Engine();
        engine.Evaluate("""
            var closed = 0;
            Object.getPrototypeOf([][Symbol.iterator]()).return = function () { closed++; return {}; };
            try { new WeakSet([{}, 1]); } catch (e) { }
            closed
            """).Should().Be(1);
    }
}
