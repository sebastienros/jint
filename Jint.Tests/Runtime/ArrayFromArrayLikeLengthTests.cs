#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <a href="https://tc39.es/ecma262/#sec-array.from">Array.from</a> and
/// <a href="https://tc39.es/ecma262/#sec-array.fromasync">Array.fromAsync</a> read the length of an array-like once,
/// before the first element. What a mapper or a getter does to the length later changes neither the number of steps nor
/// the length of the result. The expected values are those of Node.
/// </summary>
public class ArrayFromArrayLikeLengthTests
{
    private const string Harness = """
        function C(length) { this.constructedWith = length; }
        function withoutIterator(source) { source[Symbol.iterator] = undefined; return source; }
        function bytes(length) { return withoutIterator(new Uint8Array(new ArrayBuffer(length, { maxByteLength: 8 }))); }
        var log = [];
        var logged = new Proxy({ length: 2, 0: 'a', 1: 'b' }, { get(target, key) { log.push(String(key)); return target[key]; } });
        """;

    private const string Grows = "{ length: 2, 0: 'a', 1: 'b', 2: 'c' }";
    private const string Shrinks = "{ length: 3, 0: 'a', 1: 'b', 2: 'c' }";

    [Theory]
    [InlineData($"var s = {Grows}; Array.from(s, v => {{ s.length = 3; return v; }})", """["a","b"]""")]
    [InlineData($"var s = {Grows}; Array.from(s, (v, i) => {{ if (i === 1) {{ s.length = 3; }} return v + i; }})", """["a0","b1"]""")]
    [InlineData($"var s = {Shrinks}; Array.from(s, v => {{ s.length = 1; return v; }})", """["a","b","c"]""")]
    [InlineData($"var s = {Shrinks}; Array.from(s, v => {{ s.length = 0; delete s[1]; return String(v); }})", """["a","undefined","c"]""")]
    [InlineData("var s = { length: 2, get 0() { this.length = 3; return 'a'; }, 1: 'b', 2: 'c' }; Array.from(s)", """["a","b"]""")]
    [InlineData($"var s = {Grows}; Array.from.call(C, s, v => {{ s.length = 3; return v; }})", """{"0":"a","1":"b","constructedWith":2,"length":2}""")]
    [InlineData($"var s = {Shrinks}; Array.from.call(C, s, v => {{ s.length = 1; return v; }})", """{"0":"a","1":"b","2":"c","constructedWith":3,"length":3}""")]
    [InlineData("var s = withoutIterator(['a', 'b']); Array.from(s, v => { if (s.length < 9) { s.push('x'); } return v; })", """["a","b"]""")]
    [InlineData("var s = withoutIterator(['a', 'b', 'c']); Array.from(s, v => { s.length = 1; return String(v); })", """["a","undefined","undefined"]""")]
    [InlineData("var s = bytes(2); Array.from(s, v => { s.buffer.resize(4); return v; })", "[0,0]")]
    [InlineData("var s = bytes(3); Array.from(s, v => { s.buffer.resize(1); return String(v); })", """["0","undefined","undefined"]""")]
    [InlineData("Array.from(logged, v => v); log", """["Symbol(Symbol.iterator)","length","0","1"]""")]
    public void TheLengthIsReadOnce(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.SetValue("result", engine.Evaluate(script));
        engine.Evaluate("JSON.stringify(result)").AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData($"var s = {Grows}; Array.fromAsync(s, v => {{ s.length = 3; return v; }})", """["a","b"]""")]
    [InlineData($"var s = {Shrinks}; Array.fromAsync(s, v => {{ s.length = 1; return v; }})", """["a","b","c"]""")]
    [InlineData("Array.fromAsync(logged, v => v).then(() => log)", """["Symbol(Symbol.asyncIterator)","Symbol(Symbol.iterator)","length","0","1"]""")]
    public async Task TheLengthIsReadOnceByFromAsync(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute(Harness);
        engine.SetValue("result", await engine.EvaluateAsync(script));
        engine.Evaluate("JSON.stringify(result)").AsString().Should().Be(expected);
    }
}
