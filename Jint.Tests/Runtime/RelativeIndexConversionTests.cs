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

    /// <summary>
    /// An index is compared with the length as a Number, before it becomes a machine integer: past 2^31, 2^32 and 2^63 a
    /// cast answers with another index. <c>sparse</c> is longer than any .NET array and than the elements it stores.
    /// </summary>
    [Theory]
    [InlineData("new Uint8Array([7, 8]).includes(7, 2 ** 31)", "false")]
    [InlineData("new Uint8Array([7, 8]).includes(7, 2 ** 32)", "false")]
    [InlineData("new Float64Array([7, 8]).includes(7, 2 ** 32)", "false")]
    [InlineData("new Uint8Array([7, 8]).indexOf(7, 2 ** 31)", "-1")]
    [InlineData("new Uint8Array([7, 8]).indexOf(7, 1e300)", "-1")]
    [InlineData("new Uint8Array([7, 8]).indexOf(8, -(2 ** 32))", "1")]
    [InlineData("new Uint8Array([7, 8]).lastIndexOf(7, -(2 ** 32))", "-1")]
    [InlineData("new Uint8Array([7, 8]).lastIndexOf(7, -1e300)", "-1")]
    [InlineData("new Uint8Array([7, 8]).lastIndexOf(8, 1e300)", "1")]
    [InlineData("new Uint8Array([7, 8]).lastIndexOf(8, undefined)", "-1")]
    [InlineData("new Uint8Array([7, 8]).lastIndexOf(8)", "1")]
    [InlineData("sparse.includes(1, 2.5e9)", "false")]
    [InlineData("sparse.includes(1, -5e8)", "false")]
    [InlineData("sparse.includes(undefined, 2.5e9)", "true")]
    [InlineData("sparse.indexOf(1, 2.5e9)", "-1")]
    [InlineData("sparse.indexOf(1, -5e8)", "-1")]
    [InlineData("sparse.lastIndexOf(1, 2.5e9)", "0")]
    [InlineData("sparse.lastIndexOf(1, -4e9)", "-1")]
    [InlineData("Array.prototype.indexOf.call({ length: 2 ** 32 + 10, 2: 'x', 12: 'x' }, 'x', -(2 ** 32) - 8)", "2")]
    [InlineData("'abc'.substring(0, 1e300)", "abc")]
    [InlineData("'abc'.substring(3e9, 1)", "bc")]
    [InlineData("'abc'.substring(-1e300, 2)", "ab")]
    [InlineData("'abc'.substr(1, 1e300)", "bc")]
    [InlineData("'abc'.substr(1, -1e300)", "")]
    [InlineData("'abc'.slice(0, 2 ** 31)", "abc")]
    [InlineData("'abc'.slice(-1e300, 2)", "ab")]
    [InlineData("'abc'.startsWith('abc', Infinity)", "false")]
    [InlineData("'abc'.startsWith('c', 2 ** 32 + 2)", "false")]
    [InlineData("'abc'.startsWith('b', -(2 ** 32) + 1)", "false")]
    [InlineData("'abc'.endsWith('c', Infinity)", "true")]
    [InlineData("'abc'.endsWith('c', 2 ** 32)", "true")]
    [InlineData("'abc'.endsWith('a', -(2 ** 32) + 1)", "false")]
    [InlineData("'abc'.includes('a', 2 ** 32)", "false")]
    [InlineData("'abc'.includes('', 1e300)", "true")]
    [InlineData("'abc'.indexOf('', 1e300)", "3")]
    [InlineData("'abc'.indexOf('c', -1e300)", "2")]
    [InlineData("'abc'.lastIndexOf('a', -1e300)", "0")]
    [InlineData("'abc'.lastIndexOf('', 2 ** 32)", "3")]
    public void AnIndexOutsideTheIntegerRangeIsClamped(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute("var sparse = [1]; sparse.length = 3e9;");

        engine.Evaluate($"String({expression})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// Every method that takes a range reads it the same way, whatever it is a method of. The model is the text of
    /// https://tc39.es/ecma262/#sec-toclampedindex.
    /// </summary>
    [Theory]
    [InlineData("(start, end) => [0, 1, 2, 3, 4].slice(start, end)")]
    [InlineData("(start, end) => filled([9, 9, 9, 9, 9].fill(0, start, end))")]
    [InlineData("(start, end) => moved([0, 1, 2, 3, 4].copyWithin(0, start, end), count(start, end))")]
    [InlineData("(start, end) => [0, 1, 2, 3, 4].splice(start, count(start, end))")]
    [InlineData("(start, end) => { const kept = [0, 1, 2, 3, 4].toSpliced(start, count(start, end)); return [0, 1, 2, 3, 4].filter(x => !kept.includes(x)); }")]
    [InlineData("(start, end) => new Uint8Array([0, 1, 2, 3, 4]).slice(start, end)")]
    [InlineData("(start, end) => new Uint8Array([0, 1, 2, 3, 4]).subarray(start, end)")]
    [InlineData("(start, end) => filled(new Uint8Array([9, 9, 9, 9, 9]).fill(0, start, end))")]
    [InlineData("(start, end) => moved(new Uint8Array([0, 1, 2, 3, 4]).copyWithin(0, start, end), count(start, end))")]
    [InlineData("(start, end) => new Uint8Array(new Uint8Array([0, 1, 2, 3, 4]).buffer.slice(start, end))")]
    [InlineData("(start, end) => { const shared = new SharedArrayBuffer(5); new Uint8Array(shared).set([0, 1, 2, 3, 4]); return new Uint8Array(shared.slice(start, end)); }")]
    [InlineData("(start, end) => Array.from('01234'.slice(start, end), Number)")]
    [InlineData("(start, end) => Array.from('01234'.substr(start, count(start, end)), Number)")]
    public void EveryRangeMethodClampsTheSameWay(string method)
    {
        new Engine().Evaluate($$"""
            const values = [undefined, NaN, -Infinity, -1e300, -(2 ** 32) - 1, -(2 ** 31), -5, -2, -0.5, 0, 1.9, 4, 5, 2 ** 31, 2 ** 32 + 1, 1e300, Infinity];
            const clamp = value => {
              const index = Math.trunc(value) || 0;
              return Math.min(Math.max(index < 0 ? 5 + index : index, 0), 5);
            };
            const range = (start, end) => [clamp(start), end === undefined ? 5 : clamp(end)];
            const count = (start, end) => { const [from, to] = range(start, end); return Math.max(to - from, 0); };
            // Where fill wrote its 0, and what copyWithin moved to the front when it left the rest as it was.
            const filled = array => [0, 1, 2, 3, 4].filter(i => array[i] === 0);
            const moved = (array, count) => array.slice(count).every((x, i) => x === count + i) ? array.slice(0, count) : array;
            const method = {{method}};
            const wrong = [];
            for (const start of values) {
              for (const end of values) {
                const [from, to] = range(start, end);
                const actual = Array.from(method(start, end)).join(), expected = [0, 1, 2, 3, 4].filter(x => x >= from && x < to).join();
                if (actual !== expected) wrong.push(`(${start}, ${end}): ${actual} instead of ${expected}`);
              }
            }
            wrong.join('\n');
            """).AsString().Should().BeEmpty();
    }
}
