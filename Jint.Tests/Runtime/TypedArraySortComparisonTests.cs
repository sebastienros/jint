#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma262/#sec-comparetypedarrayelements takes the Number that the comparison function returns as it is.
/// Converted to an integer, every result between -1 and 1 made two elements equal.
/// </summary>
public class TypedArraySortComparisonTests
{
    [TestCase("Float64Array", "[0.9, 0.5, 0.7, 0.1]", "(a, b) => a - b", "0.1,0.5,0.7,0.9")]
    [TestCase("Float64Array", "[0.9, 0.5, 0.7, 0.1]", "(a, b) => b - a", "0.9,0.7,0.5,0.1")]
    [TestCase("Float32Array", "[0.75, 0.5, 0.625, 0.25]", "(a, b) => a - b", "0.25,0.5,0.625,0.75")]
#if NET
    [TestCase("Float16Array", "[0.75, 0.5, 0.625, 0.25]", "(a, b) => a - b", "0.25,0.5,0.625,0.75")]
#endif
    [TestCase("Int8Array", "[3, 1, 2]", "(a, b) => (a - b) / 10", "1,2,3")]
    [TestCase("Int8Array", "[3, 1, 2]", "(a, b) => a < b ? -0.5 : 0.5", "1,2,3")]
    [TestCase("Int8Array", "[3, 1, 2]", "(a, b) => a < b ? -1e10 : 1e10", "1,2,3")]
    [TestCase("Int8Array", "[3, 1, 2]", "(a, b) => a < b ? -Infinity : Infinity", "1,2,3")]
    [TestCase("Int8Array", "[3, 1, 2]", "(a, b) => a < b ? '-0.5' : '0.5'", "1,2,3")]
    [TestCase("Int8Array", "[3, 1, 2]", "() => NaN", "3,1,2")]
    [TestCase("Int8Array", "[3, 1, 2]", "() => -0", "3,1,2")]
    [TestCase("Int8Array", "[3, 1, 2]", "() => undefined", "3,1,2")]
    [TestCase("BigInt64Array", "[3n, 1n, 2n]", "(a, b) => a < b ? -0.5 : 0.5", "1,2,3")]
    public void TheSignOfTheResultOrders(string type, string elements, string compare, string expected)
    {
        var engine = new Engine();
        engine.Execute($"var source = new {type}({elements}), before = source.join();");

        engine.Evaluate($"source.toSorted({compare}).join()").AsString().Should().Be(expected);
        engine.Evaluate("source.join() === before").AsBoolean().Should().BeTrue();
        engine.Evaluate($"source.sort({compare}).join()").AsString().Should().Be(expected);

        // a plain array orders by the same rule
        engine.Evaluate($"{elements}.sort({compare}).join()").AsString().Should().Be(expected);
    }
}
