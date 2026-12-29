using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class MapTests
{
    [Test]
    public void ShouldThrowWhenCalledWithoutNew()
    {
        var e = Invoking(() => new Engine().Execute("const m = new Map(); Map.call(m,[]);")).Should().ThrowExactly<JavaScriptException>().Which;
        e.Message.Should().Be("Constructor Map requires 'new'");
    }

    [Test]
    public void NegativeZeroKeyConvertsToPositiveZero()
    {
        const string Script = @"
            var map = new Map();
            map.set(-0, ""foo"");
            var k;
            map.forEach(function (value, key) {
              k = 1 / key;
            });
            return k === Infinity && map.get(+0) === ""foo"";";

        new Engine().Evaluate(Script).AsBoolean().Should().BeTrue();
    }

    [Test]
    public void KeysIteratorToleratesDeletionDuringIteration()
    {
        const string Script = @"
            var map = new Map([['a', 1], ['b', 2], ['c', 3]]);
            var count = 0;
            for (var key of map.keys()) { map.delete(key); count++; }
            return count + '/' + map.size;";

        new Engine().Evaluate(Script).AsString().Should().Be("3/0");
    }

    [Test]
    public void ValuesIteratorToleratesDeletionDuringIteration()
    {
        const string Script = @"
            var map = new Map([['a', 1], ['b', 2], ['c', 3]]);
            var keys = ['a', 'b', 'c'];
            var count = 0;
            for (var value of map.values()) { map.delete(keys[count]); count++; }
            return count + '/' + map.size;";

        new Engine().Evaluate(Script).AsString().Should().Be("3/0");
    }

    [Test]
    public void KeysIteratorSeesEntryAddedDuringIteration()
    {
        const string Script = @"
            var map = new Map([['a', 1]]);
            var seen = [];
            for (var key of map.keys()) { seen.push(key); if (key === 'a') map.set('b', 2); }
            return seen.join(',');";

        new Engine().Evaluate(Script).AsString().Should().Be("a,b");
    }

    [Test]
    public void ValuesIteratorSkipsEntryDeletedAhead()
    {
        const string Script = @"
            var map = new Map([['a', 1], ['b', 2], ['c', 3]]);
            var seen = [];
            for (var value of map.values()) { seen.push(value); if (value === 1) map.delete('b'); }
            return seen.join(',');";

        new Engine().Evaluate(Script).AsString().Should().Be("1,3");
    }

    [Test]
    public void KeysAndValuesIteratorsProduceExpectedSequence()
    {
        var engine = new Engine();
        engine.Execute("var map = new Map([['a', 1], ['b', 2], ['c', 3]]);");
        engine.Evaluate("[...map.keys()].join(',')").AsString().Should().Be("a,b,c");
        engine.Evaluate("[...map.values()].join(',')").AsString().Should().Be("1,2,3");
    }

    [Test]
    public void HasProperIteratorPrototypeChain()
    {
        const string Script = @"
        // Iterator instance
        var iterator = new Map()[Symbol.iterator]();
        // %MapIteratorPrototype%
        var proto1 = Object.getPrototypeOf(iterator);
        // %IteratorPrototype%
        var proto2 = Object.getPrototypeOf(proto1);";

        var engine = new Engine();
        engine.Execute(Script);
        engine.Evaluate("proto2.hasOwnProperty(Symbol.iterator)").AsBoolean().Should().BeTrue();
        engine.Evaluate("!proto1.hasOwnProperty(Symbol.iterator)").AsBoolean().Should().BeTrue();
        engine.Evaluate("!iterator.hasOwnProperty(Symbol.iterator)").AsBoolean().Should().BeTrue();
        engine.Evaluate("iterator[Symbol.iterator]() === iterator").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// The constructor checks its adder before it asks the iterable for an iterator
    /// (<a href="https://tc39.es/ecma262/#sec-map-iterable">Map, steps 5 to 7</a>). <c>Map</c> and <c>WeakMap</c> asked
    /// first, and left that iterator open.
    /// </summary>
    [TestCase("Map")]
    [TestCase("WeakMap")]
    [TestCase("Set")]
    [TestCase("WeakSet")]
    public void AnAdderThatIsNoFunctionLeavesTheIterableAlone(string constructor)
    {
        new Engine().Evaluate($$"""
            const log = [];
            const iterable = {
                get [Symbol.iterator]() {
                    log.push('read');
                    return () => { log.push('called'); return [][Symbol.iterator](); };
                },
            };
            let error = 'nothing thrown';
            try {
                Reflect.construct({{constructor}}, [iterable], Object.assign(function () { }, { prototype: {} }));
            } catch (e) {
                error = e.constructor.name;
            }
            error + ':' + log.join()
            """).AsString().Should().Be("TypeError:");
    }

    // https://tc39.es/proposal-array-grouping/#sec-map.groupby
    // Two keys are the same group when SameValue says so, and NaN is the same value as NaN.
    [TestCase("[1, 2, 3], () => NaN", "[[null,[1,2,3]]]")]
    [TestCase("[1, 2, 3, 4], x => x % 2 ? NaN : 0", "[[null,[1,3]],[0,[2,4]]]")]
    [TestCase("[1, 2, 3], x => x % 2 ? -0 : 0", "[[0,[1,2,3]]]")]
    [TestCase("['1', 1, '1'], x => x", "[[\"1\",[\"1\",\"1\"]],[1,[1]]]")]
    public void GroupByKeepsEveryValueOfAKey(string arguments, string expected)
    {
        new Engine().Evaluate($"JSON.stringify([...Map.groupBy({arguments})])").AsString().Should().Be(expected);
    }
}
