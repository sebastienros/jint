namespace Jint.Tests.Runtime;

/// <summary>
/// <see href="https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next">%ArrayIteratorPrototype%.next</see> reads
/// <c>[[ArrayLikeNextIndex]]</c> into a local before it gets the length, and stores that local plus one before it
/// gets the element. Both reads can run script — a <c>length</c> getter on an array-like, an element getter, or a
/// getter on the prototype a hole reads through — and that script can call <c>next</c> on the same iterator. The
/// nested call then sees the index the outer one has already claimed, and the outer one answers the index it read,
/// whatever the nested call stored. test262 covers the <c>length</c> re-entry for a keys iterator
/// (<c>built-ins/ArrayIteratorPrototype/next/next-reads-index-before-length.js</c>); these cover the other kinds, the
/// element re-entry, the array lane and the <c>for-of</c> value lane. Every expected string is Node's answer.
/// </summary>
public class ArrayIteratorIndexOrderTests
{
    private static string Evaluate(string script) => new Engine().Evaluate(script).AsString();

    [Theory]
    [InlineData("keys", "0 | 0 | 1 false")]
    [InlineData("values", "a | a | b false")]
    [InlineData("entries", "0,a | 0,a | 1,b false")]
    public void ANextFromTheLengthGetterDoesNotMoveTheOuterIndex(string kind, string expected)
    {
        Evaluate($$"""
            var it, nested = false, inner;
            var al = { 0: 'a', 1: 'b', get length() { if (!nested) { nested = true; inner = it.next().value; } return 2; } };
            it = Array.prototype.{{kind}}.call(al);
            var outer = it.next().value;
            var third = it.next();
            String(inner) + ' | ' + String(outer) + ' | ' + String(third.value) + ' ' + third.done;
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("values", "b | a | c false")]
    [InlineData("entries", "1,b | 0,a | 2,c false")]
    public void ANextFromAnArrayLikeElementGetterTakesTheFollowingIndex(string kind, string expected)
    {
        Evaluate($$"""
            var it, nested = false, inner;
            var al = { length: 3, get 0() { if (!nested) { nested = true; inner = it.next().value; } return 'a'; }, 1: 'b', 2: 'c' };
            it = Array.prototype.{{kind}}.call(al);
            var outer = it.next().value;
            var third = it.next();
            String(inner) + ' | ' + String(outer) + ' | ' + String(third.value) + ' ' + third.done;
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("values", "b | a | c false")]
    [InlineData("entries", "1,b | 0,a | 2,c false")]
    public void ANextFromAHoleReadThroughThePrototypeTakesTheFollowingIndex(string kind, string expected)
    {
        Evaluate($$"""
            var it, nested = false, inner;
            var arr = [, 'b', 'c'];
            Object.setPrototypeOf(arr, { get 0() { if (!nested) { nested = true; inner = it.next().value; } return 'a'; } });
            it = Array.prototype.{{kind}}.call(arr);
            var outer = it.next().value;
            var third = it.next();
            String(inner) + ' | ' + String(outer) + ' | ' + String(third.value) + ' ' + third.done;
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("var al = { length: 3, get 0() { if (!nested) { nested = true; seen.push('inner ' + it.next().value); } return 'a'; }, 1: 'b', 2: 'c' };", "inner b,a,c")]
    [InlineData("var al = [, 'b', 'c']; Object.setPrototypeOf(al, { get 0() { if (!nested) { nested = true; seen.push('inner ' + it.next().value); } return 'a'; } });", "inner b,a,c")]
    [InlineData("var al = { 0: 'a', 1: 'b', 2: 'c', get length() { if (!nested) { nested = true; seen.push('inner ' + it.next().value); } return 3; } };", "inner a,a,b,c")]
    public void ForOfOverTheIteratorKeepsTheSameOrder(string source, string expected)
    {
        Evaluate($$"""
            var it, nested = false, seen = [];
            {{source}}
            it = Array.prototype.values.call(al);
            for (var v of it) seen.push(v);
            seen.join(',');
            """).Should().Be(expected);
    }
}
