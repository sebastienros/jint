#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The collections that take an iterable (https://tc39.es/ecma262/#sec-add-entries-from-iterable,
/// https://tc39.es/ecma262/#sec-set-iterable) add to themselves without a call while script left the adder alone, and read
/// an array by index where nothing can tell. Each row looks at something that could tell.
/// </summary>
public class CollectionsFromIterableTests
{
    [TestCase("new Map([['a', 1], ['b', 2], ['a', 3]])", "a=3,b=2")]
    [TestCase("new Map([[-0, 1], [NaN, 2], [NaN, 3]])", "0=1,NaN=3")]
    [TestCase("new Map([[], [1], { 0: 'k', 1: 'v' }])", "undefined=undefined,1=undefined,k=v")]
    [TestCase("new Map(new Map([['a', 1], ['b', 2]]))", "a=1,b=2")]
    [TestCase("new Map((function* () { yield ['a', 1]; yield ['b', 2]; })())", "a=1,b=2")]
    [TestCase("new (class extends Map {})([['a', 1]])", "a=1")]
    [TestCase("new (class extends Map { set(k, v) { return super.set(k + '!', v); } })([['a', 1]])", "a!=1")]
    public void MapTakesEntries(string expression, string expected)
    {
        new Engine().Evaluate($"Array.from({expression}).map(e => e.map(String).join('=')).join()").AsString().Should().Be(expected);
    }

    [TestCase("new Set([1, 2, 1, NaN, NaN, '1'])", "1,2,NaN,1")]
    [TestCase("new Set([-0])", "0")]
    [TestCase("new Set([1, , 3])", "1,undefined,3")]
    [TestCase("new Set(new Set([1, 2]))", "1,2")]
    [TestCase("new Set('hello')", "h,e,l,o")]
    [TestCase("new (class extends Set {})([1, 2])", "1,2")]
    [TestCase("new (class extends Set { add(v) { return super.add(v * 2); } })([1, 2])", "2,4")]
    public void SetTakesValues(string expression, string expected)
    {
        new Engine().Evaluate($"Array.from({expression}).map(v => Object.is(v, -0) ? '-0' : String(v)).join()").AsString().Should().Be(expected);
    }

    [Test]
    public void AReplacedAdderIsCalledForEachElement()
    {
        var result = new Engine().Evaluate("""
            var log = [];
            var set = Map.prototype.set, add = Set.prototype.add;
            Map.prototype.set = function (k, v) { log.push(k + '=' + v); return set.call(this, k, v); };
            Set.prototype.add = function (v) { log.push(v); return add.call(this, v); };
            new Map([['a', 1], ['b', 2]]);
            new Set([3, 4]);
            log.join();
            """);

        result.AsString().Should().Be("a=1,b=2,3,4");
    }

    [Test]
    public void AnElementGetterSeesAndChangesTheLength()
    {
        var result = new Engine().Evaluate("""
            var source = [1, 2];
            Object.defineProperty(source, 0, { get() { if (source.length < 4) source.push('new'); return 'got'; } });
            Array.from(new Set(source)).join();
            """);

        result.AsString().Should().Be("got,2,new");
    }

    [Test]
    public void AReplacedIteratorIsUsedAndReadOnce()
    {
        var result = new Engine().Evaluate("""
            var reads = 0, source = [1, 2];
            Object.defineProperty(source, Symbol.iterator, { get() { reads++; return function* () { yield 'own'; }; } });
            Array.from(new Set(source)).join() + ' ' + reads;
            """);

        result.AsString().Should().Be("own 1");
    }

    [TestCase("new Map(source)")]
    [TestCase("Object.fromEntries(source)")]
    public void AnEntryThatIsNoObjectClosesTheIterator(string expression)
    {
        var result = new Engine().Evaluate($$"""
            var closed = 0;
            Object.getPrototypeOf([][Symbol.iterator]()).return = function () { closed++; return {}; };
            var source = [['a', 1], 5], name;
            try { {{expression}}; } catch (e) { name = e.name; }
            name + ' ' + closed;
            """);

        result.AsString().Should().Be("TypeError 1");
    }

    [Test]
    public void AnEntryThatThrowsClosesAnIteratorWhoseReturnItAdded()
    {
        var result = new Engine().Evaluate("""
            var closed = 0, caught;
            var entry = { get 0() { Object.getPrototypeOf([][Symbol.iterator]()).return = function () { closed++; return {}; }; throw 'entry'; } };
            try { new Map([entry]); } catch (e) { caught = e; }
            caught + ' ' + closed;
            """);

        result.AsString().Should().Be("entry 1");
    }

    [Test]
    public void EntriesReadTheirElementsInOrder()
    {
        var result = new Engine().Evaluate("""
            var log = [];
            var entry = ['k', 'v'];
            Object.defineProperty(entry, 0, { get() { log.push(0); return 'k'; } });
            Object.defineProperty(entry, 1, { get() { log.push(1); return 'v'; } });
            Array.prototype[1] = 'inherited';
            var map = new Map([entry, ['short']]), object = Object.fromEntries([['short']]);
            delete Array.prototype[1];
            log.join() + ' ' + map.get('k') + ' ' + map.get('short') + ' ' + object.short;
            """);

        result.AsString().Should().Be("0,1 v inherited inherited");
    }

    [Test]
    public void ALongSourceWithFewElementsMakesASmallCollection()
    {
        var engine = new Engine();

        engine.Evaluate("new Set(Array(100000).fill(1)).size").AsNumber().Should().Be(1);
        engine.Evaluate("new Set(Array.from({ length: 1000 }, (_, i) => i)).size").AsNumber().Should().Be(1000);
    }

    [TestCase("new Set(source)", "1")]
    [TestCase("new Map(source)", "[1, 2]")]
    public void ALimitStopsALongSource(string expression, string element)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token));
        engine.SetValue("cancel", new Action(cancellation.Cancel));

        // The first element cancels, so that only the loop of the built-in is left to notice.
        engine.Execute($$"""
            var source = Array(50000).fill({{element}});
            Object.defineProperty(source, 0, { get() { cancel(); return {{element}}; } });
            """);
        engine.Invoking(e => e.Execute(expression)).Should().Throw<ExecutionCanceledException>();
    }
}
