#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The <c>Array.prototype</c> methods that write through <c>Set(O, P, V, true)</c> on an array that
/// <c>Object.preventExtensions</c> closed. A write that would create a property is refused with a TypeError
/// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor), and that includes moving an element into a hole.
/// The dense lanes of <c>push</c>, <c>unshift</c>, <c>splice</c> and <c>shift</c> used to grow or fill the array instead.
/// </summary>
public class ArrayNonExtensibleTests
{
    // "_" is a hole; the expected values are what V8 answers.
    [Theory]
    [InlineData("[1, 2, 3]", "push(9)", "TypeError [1,2,3]")]
    [InlineData("[]", "push(9)", "TypeError []")]
    [InlineData("new Array(2)", "push(9)", "TypeError [_,_]")]
    [InlineData("[, 1, , 3]", "push(9)", "TypeError [_,1,_,3]")]
    [InlineData("[1, 2, 3]", "push()", "3 [1,2,3]")]
    [InlineData("[1, 2, 3]", "unshift(9)", "TypeError [1,2,3]")]
    [InlineData("[, 1, , 3]", "unshift(9)", "TypeError [_,1,_,3]")]
    [InlineData("[1, 2, 3]", "unshift()", "3 [1,2,3]")]
    [InlineData("[1, 2, 3]", "splice(0, 0, 9)", "TypeError [1,2,3]")]
    [InlineData("[, 1, , 3]", "splice(0, 0, 9)", "TypeError [_,1,_,3]")]
    [InlineData("[, 1, , 3]", "splice(0, 1)", "TypeError [_,1,_,3]")]
    [InlineData("[, 1, , 3]", "splice(0, 2, 7, 8)", "TypeError [_,1,_,3]")]
    [InlineData("[, 1, , 3]", "shift()", "TypeError [_,1,_,3]")]
    // Nothing is created by these, so they work on a non-extensible array as on any other.
    [InlineData("[1, 2, 3]", "splice(0, 1)", "1 [2,3]")]
    [InlineData("[1, 2, 3]", "splice(0, 2, 7, 8)", "1,2 [7,8,3]")]
    [InlineData("[1, 2, 3]", "shift()", "1 [2,3]")]
    [InlineData("[1, 2, 3]", "pop()", "3 [1,2]")]
    public void AWriteThatWouldCreateAnElementIsRefused(string array, string call, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($$"""
            (() => {
                const array = Object.preventExtensions({{array}});
                let answer;
                try { answer = array.{{call}}; } catch (e) { answer = e.constructor.name; }
                const elements = Array.from({ length: array.length }, (_, i) => i in array ? array[i] : '_');
                return `${answer} [${elements}]`;
            })()
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The result a species constructor returns is written with CreateDataPropertyOrThrow
    /// (https://tc39.es/ecma262/#sec-createdatapropertyorthrow), which a non-extensible array refuses as well.
    /// </summary>
    [Theory]
    [InlineData("slice(0, 1)", "TypeError")]
    [InlineData("slice(0, 0)", "0")]
    [InlineData("splice(0, 1)", "TypeError")]
    [InlineData("splice(0, 0)", "0")]
    [InlineData("concat([4])", "TypeError")]
    [InlineData("concat(4)", "TypeError")]
    [InlineData("map(x => x)", "TypeError")]
    [InlineData("filter(x => true)", "TypeError")]
    [InlineData("filter(x => false)", "0")]
    [InlineData("flat()", "TypeError")]
    public void ANonExtensibleSpeciesResultIsNotFilled(string call, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($$"""
            (() => {
                const array = [1, 2, 3];
                array.constructor = { [Symbol.species]: function () { return Object.preventExtensions([]); } };
                try { return String(array.{{call}}.length); } catch (e) { return e.constructor.name; }
            })()
            """).AsString().Should().Be(expected);
    }
}
