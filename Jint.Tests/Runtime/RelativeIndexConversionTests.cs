#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The relative-index built-ins convert each index argument exactly once: <c>Array.prototype.slice</c> takes
/// <c>? ToClampedIndex(start, len)</c> (https://tc39.es/ecma262/#sec-array.prototype.slice,
/// https://tc39.es/ecma262/#sec-toclampedindex), and its siblings likewise run one ToIntegerOrInfinity per
/// argument. A <c>valueOf</c> counts the calls, and its second answer would move the index, so a double
/// conversion shows in both the result and the count. Expected values are Node's.
/// </summary>
public class RelativeIndexConversionTests
{
    private const string Harness = """
        function counted(value) { return { n: 0, valueOf() { this.n++; return value + this.n - 1; } }; }
        function probe(f, first, second, third) {
          var a = counted(first), b = counted(second), c = counted(third);
          var r = f(a, b, c);
          if (ArrayBuffer.isView(r)) r = Array.from(r);
          else if (r instanceof ArrayBuffer) r = r.byteLength;
          return JSON.stringify(r) + ' ' + [a.n, b.n, c.n].join();
        }
        var arr = () => ['a', 'b', 'c', 'd', 'e'];
        var ta = () => new Uint8Array([1, 2, 3, 4, 5]);
        var s = 'abcde';
        """;

    [Theory]
    [InlineData("probe((a, b) => arr().slice(a, b), 1, 3, 2)", "[\"b\",\"c\"] 1,1,0")]
    [InlineData("probe((a, b) => arr().slice(a, b), -4, -1, 2)", "[\"b\",\"c\",\"d\"] 1,1,0")]
    [InlineData("probe((a) => arr().slice(a), 1, 3, 2)", "[\"b\",\"c\",\"d\",\"e\"] 1,0,0")]
    [InlineData("probe((a, b) => arr().splice(a, b), 1, 3, 2)", "[\"b\",\"c\",\"d\"] 1,1,0")]
    [InlineData("probe((a, b) => arr().toSpliced(a, b), 1, 3, 2)", "[\"a\",\"e\"] 1,1,0")]
    [InlineData("probe((a, b) => arr().fill('x', a, b), 1, 3, 2)", "[\"a\",\"x\",\"x\",\"d\",\"e\"] 1,1,0")]
    [InlineData("probe((a, b, c) => arr().copyWithin(a, b, c), 1, 3, 2)", "[\"a\",\"b\",\"c\",\"d\",\"e\"] 1,1,1")]
    [InlineData("probe((a) => arr().indexOf('b', a), 1, 3, 2)", "1 1,0,0")]
    [InlineData("probe((a) => arr().lastIndexOf('b', a), 1, 3, 2)", "1 1,0,0")]
    [InlineData("probe((a) => arr().includes('b', a), 1, 3, 2)", "true 1,0,0")]
    [InlineData("probe((a) => arr().at(a), 1, 3, 2)", "\"b\" 1,0,0")]
    [InlineData("probe((a) => arr().with(a, 'z'), 1, 3, 2)", "[\"a\",\"z\",\"c\",\"d\",\"e\"] 1,0,0")]
    [InlineData("probe((a, b) => ta().slice(a, b), 1, 3, 2)", "[2,3] 1,1,0")]
    [InlineData("probe((a, b) => ta().slice(a, b), -4, -1, 2)", "[2,3,4] 1,1,0")]
    [InlineData("probe((a, b) => ta().subarray(a, b), 1, 3, 2)", "[2,3] 1,1,0")]
    [InlineData("probe((a, b, c) => ta().fill(c, a, b), 1, 3, 2)", "[1,2,2,4,5] 1,1,1")]
    [InlineData("probe((a, b, c) => ta().copyWithin(a, b, c), 1, 3, 2)", "[1,2,3,4,5] 1,1,1")]
    [InlineData("probe((a) => ta().indexOf(2, a), 1, 3, 2)", "1 1,0,0")]
    [InlineData("probe((a) => ta().lastIndexOf(2, a), 1, 3, 2)", "1 1,0,0")]
    [InlineData("probe((a) => ta().includes(2, a), 1, 3, 2)", "true 1,0,0")]
    [InlineData("probe((a) => ta().at(a), 1, 3, 2)", "2 1,0,0")]
    [InlineData("probe((a, b, c) => ta().with(a, c), 1, 3, 2)", "[1,2,3,4,5] 1,0,1")]
    [InlineData("probe((a) => { var t = ta(); t.set([9], a); return t; }, 1, 3, 2)", "[1,9,3,4,5] 1,0,0")]
    [InlineData("probe((a, b) => s.slice(a, b), 1, 3, 2)", "\"bc\" 1,1,0")]
    [InlineData("probe((a, b) => s.substring(a, b), 1, 3, 2)", "\"bc\" 1,1,0")]
    [InlineData("probe((a, b) => s.substr(a, b), 1, 3, 2)", "\"bcd\" 1,1,0")]
    [InlineData("probe((a) => s.at(a), 1, 3, 2)", "\"b\" 1,0,0")]
    [InlineData("probe((a, b) => new ArrayBuffer(5).slice(a, b), 1, 3, 2)", "2 1,1,0")]
    [InlineData("probe((a, b) => new SharedArrayBuffer(5).slice(a, b).byteLength, 1, 3, 2)", "2 1,1,0")]
    public void EachIndexArgumentIsConvertedOnce(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Harness);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    /// <summary>The reproduction from the report: a second conversion would answer 2 and start the slice at "c".</summary>
    [Fact]
    public void SliceConvertsANonNegativeStartOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            let n = 0;
            const start = { valueOf() { return ++n; } };
            JSON.stringify(['a', 'b', 'c', 'd'].slice(start)) + ' ' + n;
            """).AsString();

        result.Should().Be("[\"b\",\"c\",\"d\"] 1");
    }
}
