#nullable enable

using Jint.Native;
using Jint.Native.Array;

namespace Jint.Tests.Runtime;

/// <summary>
/// The length of an array can be far beyond the store of its elements, and everything behind the store is a hole.
/// <c>shift</c>, <c>unshift</c> and <c>splice</c> move the elements in the store at once, and have to leave what the steps of
/// https://tc39.es/ecma262/#sec-array.prototype.splice and its neighbours leave.
/// </summary>
public class ArrayLongerThanItsStoreTests
{
    private const string Show = """
        function show(o) {
            return Object.entries(o).filter(e => e[0] !== 'length').map(e => e.join(':')).join() + '/' + o.length;
        }
        """;

    /// <summary>
    /// An array-like object takes the general steps, one index at a time.
    /// </summary>
    [Fact]
    public void AShortArrayDoesWhatAnArrayLikeObjectDoes()
    {
        var engine = new Engine();
        engine.Execute(Show);

        engine.Evaluate("""
            var failures = [];
            var makers = [
                () => [1, 2, 3],
                () => [1, , 3],
                () => [, 2, , 4, ,],
                () => { var a = []; for (var i = 0; i < 20; i++) a.push(i); a.length = 3; return a; },
                () => [],
            ];
            var calls = [['shift'], ['unshift', 8], ['unshift', 8, 9]];
            for (var start of [0, 1, 2, 3, 50, 98, 99, 100]) {
                for (var count of [0, 1, 2, 3, 60, 100]) {
                    for (var items of [[], [8], [8, 9], [6, 7, 8, 9]]) {
                        calls.push(['splice', start, count, ...items]);
                    }
                }
            }
            for (var make of makers) {
                for (var length of [undefined, 4, 7, 100]) {
                    for (var [name, ...args] of calls) {
                        var array = make();
                        if (length !== undefined && length > array.length) array.length = length;
                        var object = { length: array.length };
                        for (var k in array) object[k] = array[k];

                        var before = show(array);
                        var fromArray = array[name](...args);
                        var fromObject = Array.prototype[name].apply(object, args);
                        if (name === 'splice') { fromArray = show(fromArray); fromObject = show(fromObject); }
                        var actual = show(array) + ' -> ' + fromArray;
                        var expected = show(object) + ' -> ' + fromObject;
                        if (actual !== expected) {
                            failures.push(before + ' ' + name + '(' + args + '): ' + actual + ' instead of ' + expected);
                        }
                    }
                }
            }
            failures.length + ' ' + failures.slice(0, 5).join('\n')
            """).Should().Be("0 ");
    }

    [Theory]
    [InlineData("a.shift()", "0:2,2:4/LENGTH-1", "1")]
    [InlineData("a.unshift(9)", "0:9,1:1,2:2,4:4/LENGTH+1", "LENGTH+1")]
    [InlineData("show(a.splice(0, 1))", "0:2,2:4/LENGTH-1", "0:1/1")]
    [InlineData("show(a.splice(0, 0, 9))", "0:9,1:1,2:2,4:4/LENGTH+1", "/0")]
    [InlineData("show(a.splice(1, 1, 8, 9))", "0:1,1:8,2:9,4:4/LENGTH+1", "0:2/1")]
    [InlineData("show(a.splice(1, 2, 8, 9))", "0:1,1:8,2:9,3:4/LENGTH", "0:2/2")]
    [InlineData("show(a.splice(1))", "0:1/1", "0:2,2:4/LENGTH-1")]
    [InlineData("show(a.splice(1, a.length - 2, 9))", "0:1,1:9/3", "0:2,2:4/LENGTH-2")]
    [InlineData("show(a.splice(a.length - 1, 1))", "0:1,1:2,3:4/LENGTH-1", "/1")]
    [InlineData("show(a.splice(a.length, 0, 9))", "0:1,1:2,3:4,LENGTH:9/LENGTH+1", "/0")]
    public void ALongArrayWithFewElementsMovesThem(string script, string expectedArray, string expectedResult)
    {
        // on both sides of the longest dense store, far beyond it, and up to the longest array there is
        foreach (var length in new[] { 9_999_999L, 10_000_000L, 10_000_001L, 20_000_000L, 4_294_967_294L })
        {
            var engine = new Engine();
            engine.Execute(Show);
            var array = (JsArray) engine.Evaluate($"var a = [1, 2, , 4]; a.length = {length}; a");

            engine.Evaluate(script).ToString().Should().Be(WithLength(expectedResult, length), script + " " + length);
            engine.Evaluate("show(a)").ToString().Should().Be(WithLength(expectedArray, length), script + " " + length);
            array._dense?.Length.Should().BeLessThan(length < 10_000_002 && script.Contains("a.length, 0") ? int.MaxValue : 100);
        }
    }

    /// <summary>
    /// A store that is full takes one more element only below its limit. Beyond it the array becomes sparse.
    /// </summary>
    [Theory]
    [InlineData(ArrayInstance.MaxDenseArrayLengthInternal - 1, true)]
    [InlineData(ArrayInstance.MaxDenseArrayLengthInternal, false)]
    public void AFullStoreGrowsUpToItsLimit(int length, bool staysDense)
    {
        var engine = new Engine();
        var items = new JsValue[length];
        items[0] = 1;
        items[length - 2] = 2;
        items[length - 1] = 3;
        var array = new JsArray(engine, items);
        engine.SetValue("a", array);

        // near the end, so that the general steps have little to walk
        engine.Evaluate("a.splice(a.length - 2, 0, 9).length").Should().Be(0);

        (array._dense is not null).Should().Be(staysDense);
        engine.Evaluate("var n = a.length; [n, a[0], a[1], a[n - 4], a[n - 3], a[n - 2], a[n - 1]].join()")
            .Should().Be($"{length + 1},1,,,9,2,3");
    }

    private static string WithLength(string text, long length)
        => text.Replace("LENGTH+1", $"{length + 1}").Replace("LENGTH-1", $"{length - 1}").Replace("LENGTH-2", $"{length - 2}").Replace("LENGTH", $"{length}");
}
