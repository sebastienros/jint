#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>indexOf</c>, <c>lastIndexOf</c> (https://tc39.es/ecma262/#sec-array.prototype.indexof) and <c>includes</c>
/// (https://tc39.es/ecma262/#sec-array.prototype.includes) over a dense array share one scan. They differ in NaN, which only
/// <c>includes</c> finds, and in a hole, which only <c>includes</c> reads, as undefined.
/// </summary>
public class ArraySearchTests
{
    [TestCase("[1, 2, 1]", "1", "0 2 true")]
    [TestCase("[1, 2, 1]", "3", "-1 -1 false")]
    [TestCase("[]", "1", "-1 -1 false")]
    [TestCase("['1', true, null, 1n, {}, 1]", "1", "5 5 true")]
    [TestCase("[{ valueOf() { return 1; } }, Object(1)]", "1", "-1 -1 false")]
    [TestCase("[0, -0]", "-0", "0 1 true")]
    [TestCase("[-0]", "0", "0 0 true")]
    [TestCase("[NaN]", "NaN", "-1 -1 true")]
    [TestCase("[0.5, 1e300, Infinity]", "Infinity", "2 2 true")]
    [TestCase("[1, , 3]", "undefined", "-1 -1 true")]
    [TestCase("[1, , 3]", "3", "2 2 true")]
    [TestCase("[, , ]", "1", "-1 -1 false")]
    [TestCase("[1, undefined, 3]", "undefined", "1 1 true")]
    [TestCase("Object.assign([1], { length: 5 })", "undefined", "-1 -1 true")]
    [TestCase("Object.assign([1], { length: 5 })", "1", "0 0 true")]
    [TestCase("[null, undefined]", "null", "0 0 true")]
    [TestCase("['a', 'b', 'a']", "'a'", "0 2 true")]
    [TestCase("['a' + 1]", "'a1'", "0 0 true")]
    [TestCase("[1n, 2n]", "2n", "1 1 true")]
    [TestCase("[object, {}, object]", "object", "0 2 true")]
    [TestCase("[{}]", "object", "-1 -1 false")]
    public void ASearchComparesAsItsOperationSays(string array, string search, string expected)
    {
        Search("var object = {};", $"var a = {array};", search).Should().Be(expected);
    }

    [Test]
    public void AHoleIsReadFromThePrototype()
    {
        Search("Array.prototype[1] = 7;", "var a = [1, , 3];", "7").Should().Be("1 1 true");
    }

    [Test]
    public void TwoWrappersOfOneHostObjectAreEqual()
    {
        var engine = new Engine();
        var host = new Version(1, 2);
        engine.SetValue("first", host);
        engine.SetValue("list", new List<object> { host });

        engine.Evaluate("var a = [0, list[0]]; [a.indexOf(first), a.lastIndexOf(first), a.includes(first)].join(' ')")
            .AsString().Should().Be("1 1 true");
    }

    [TestCase("indexOf", "-1")]
    [TestCase("lastIndexOf", "-1")]
    [TestCase("includes", "false")]
    public void AStartThatShortensTheArrayIsSeen(string method, string expected)
    {
        new Engine().Evaluate($$"""
            var a = [1, 2, 3];
            String(a.{{method}}(3, { valueOf() { a.length = 1; return {{(method == "lastIndexOf" ? 2 : 0)}}; } }));
            """).AsString().Should().Be(expected);
    }

    [TestCase("indexOf", "1")]
    [TestCase("lastIndexOf", "1")]
    [TestCase("includes", "true")]
    public void AStartThatMakesAnElementAnAccessorIsSeen(string method, string expected)
    {
        new Engine().Evaluate($$"""
            var a = [1, 2, 3];
            var start = { valueOf() { Object.defineProperty(a, 1, { get() { return 'got'; } }); return {{(method == "lastIndexOf" ? 2 : 0)}}; } };
            String(a.{{method}}('got', start));
            """).AsString().Should().Be(expected);
    }

    [TestCase("1", "0 2 true")]
    [TestCase("4", "-1 -1 false")]
    public void AnArrayLikeIsSearchedToo(string search, string expected)
    {
        Search("", "var a = Object.setPrototypeOf({ 0: 1, 2: 1, length: 3 }, Array.prototype);", search).Should().Be(expected);
    }

    private static string Search(string before, string array, string search)
        => new Engine().Evaluate($"{before} {array} [a.indexOf({search}), a.lastIndexOf({search}), a.includes({search})].join(' ')").AsString();
}
