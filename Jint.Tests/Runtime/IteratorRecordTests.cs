#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// [[Done]] is a field of the <a href="https://tc39.es/ecma262/#sec-iterator-records">Iterator Record</a> that one
/// consumer makes, not a state of the iterator: what an earlier or an inner consumer of the same iterator saw does not
/// count for this one. The iterators here are built-in ones, which Jint steps without calling <c>next</c>, so that every
/// consumer gets the same object. The expected values are those of Node.
/// </summary>
public class IteratorRecordTests
{
    private const string Harness = """
        var log = [];
        function attempt(action) { try { action(); } catch (e) { log.push(e.constructor.name); } }

        // The first step throws, and the next ones go on from the second element.
        function throwsOnce() {
            var reads = 0, array = [1, 2, 3];
            Object.defineProperty(array, 0, { get() { if (reads++ === 0) { throw new Error('first'); } return 1; } });
            return array.values();
        }

        // No built-in iterator has a return method; this one shows when it would be called.
        function watchReturn() {
            Object.getPrototypeOf([][Symbol.iterator]()).return = function () { log.push('return'); return {}; };
        }

        function drainAndThrow(iterator) { while (!iterator.next().done); Array.from(iterator); throw new RangeError(); }
        """;

    private static string Run(string script)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.Execute(script);
        return engine.Evaluate("log.join()").AsString();
    }

    [Fact]
    public void AParameterPatternStepsATypedArrayIteratorThatThrewBefore()
    {
        Run("""
            var buffer = new ArrayBuffer(8, { maxByteLength: 16 });
            var iterator = new Uint8Array(buffer, 1, 4).entries();
            buffer.resize(2);
            attempt(() => (function ([,]) { })(iterator));
            attempt(() => (function ([, a]) { log.push('no error'); })(iterator));
            """).Should().Be("TypeError,TypeError");
    }

    [Theory]
    [InlineData("(function ([a]) { log.push(a); })(iterator)", "Error,2")]
    [InlineData("(function ([, a]) { log.push(a); })(iterator)", "Error,3")]
    [InlineData("(function ([...a]) { log.push(a.join('+')); })(iterator)", "Error,2+3")]
    [InlineData("var [a] = iterator; log.push(a)", "Error,2")]
    [InlineData("var a; [a] = iterator; log.push(a)", "Error,2")]
    [InlineData("for (var a of iterator) { log.push(a); }", "Error,2,3")]
    [InlineData("log.push([...iterator].join('+'))", "Error,2+3")]
    [InlineData("log.push(Array.from(iterator).join('+'))", "Error,2+3")]
    [InlineData("log.push([...new Set(iterator)].join('+'))", "Error,2+3")]
    public void AConsumerStepsAnIteratorThatThrewForAnEarlierOne(string consumer, string expected)
    {
        Run($$"""
            var iterator = throwsOnce();
            attempt(() => (function ([a]) { })(iterator));
            attempt(() => { {{consumer}} });
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("[...iterator]")]
    [InlineData("Array.from(iterator)")]
    [InlineData("(function ([...rest]) { })(iterator)")]
    [InlineData("for (var x of iterator) { }")]
    public void APatternWithoutElementsClosesAnIteratorThatAnEarlierConsumerFinished(string earlier)
    {
        Run($$"""
            var iterator = [1].values();
            {{earlier}};
            watchReturn();
            (function ([]) { })(iterator);
            var [] = iterator;
            """).Should().Be("return,return");
    }

    [Theory]
    [InlineData("[1, 2].values()", "Array.from(iterator, () => drainAndThrow(iterator))")]
    [InlineData("[1, 2].values()", "Object.groupBy(iterator, () => drainAndThrow(iterator))")]
    [InlineData("[1, 2].values()", "Set.prototype.add = () => drainAndThrow(iterator); new Set(iterator)")]
    [InlineData("[{}, {}].values()", "WeakSet.prototype.add = () => drainAndThrow(iterator); new WeakSet(iterator)")]
    [InlineData("[[1, 2], [3, 4]].values()", "Map.prototype.set = () => drainAndThrow(iterator); new Map(iterator)")]
    [InlineData("[{ get 0() { drainAndThrow(iterator); } }, {}].values()", "Object.fromEntries(iterator)")]
    [InlineData("[undefined, 2].values()", "(function ([a = drainAndThrow(iterator)]) { })(iterator)")]
    [InlineData("[undefined, 2].values()", "var [a = drainAndThrow(iterator)] = iterator")]
    [InlineData("[1, 2].values()", "for (var x of iterator) { drainAndThrow(iterator); }")]
    public void AConsumerThatFailsClosesAnIteratorThatItsCallbackDrained(string iterator, string consumer)
    {
        Run($$"""
            var iterator = {{iterator}};
            watchReturn();
            attempt(() => { {{consumer}} });
            """).Should().Be("return,RangeError");
    }

    [Fact]
    public void APatternClosesAnIteratorThatItsInitializerDrained()
    {
        Run("""
            var iterator = [undefined, 2, 3].values();
            watchReturn();
            (function ([a = [...iterator].length, b]) { log.push(a, b); })(iterator);
            """).Should().Be("2,");
        Run("""
            var iterator = [undefined, 2, 3].values();
            watchReturn();
            (function ([a = [...iterator].length]) { log.push(a); })(iterator);
            """).Should().Be("return,2");
    }
}
