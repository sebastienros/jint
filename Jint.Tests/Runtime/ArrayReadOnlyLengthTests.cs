#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An array whose <c>length</c> is non-writable refuses every index at or past that length: its
/// [[DefineOwnProperty]] returns false (https://tc39.es/ecma262/#sec-array-exotic-objects-defineownproperty-p-desc
/// step 1.f), [[Set]] reports that false, and only strict code turns it into a TypeError
/// (https://tc39.es/ecma262/#sec-putvalue). The built-ins that write with <c>Set(…, true)</c> or
/// <c>CreateDataPropertyOrThrow</c> throw, before anything is written. Expected values are Node's.
/// </summary>
public class ArrayReadOnlyLengthTests
{
    private const string ReadOnly = """
        function readOnly(values) {
          var a = values.slice();
          Object.defineProperty(a, 'length', { writable: false });
          return a;
        }
        function readOnlySpecies(values) {
          var source = values.slice();
          source.constructor = {};
          source.constructor[Symbol.species] = function () { return readOnly([]); };
          return source;
        }
        """;

    [Theory]
    [InlineData("var a = [0, 0, 0]; a.length = 2; Object.defineProperty(a, 'length', { writable: false }); a[2] = 7; [a[2], a.length, a.hasOwnProperty(2)].join()", ",2,false")]
    [InlineData("var a = readOnly([0, 0]); a[100] = 7; [a[100], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); a[100000000] = 7; [a[100000000], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); a['2'] = 7; [a[2], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); for (var i = 0; i < 4; i++) a[i] = i + 10; [a.join('|'), a.length, a[2]].join()", "10|11,2,")]
    [InlineData("var a = readOnly([0, 0]); a[2] += 1; [a[2], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); a[2]++; [a[2], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); [a[2]] = [7]; [a[2], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0]); for (a[2] in { x: 1 }); [a[2], a.length].join()", ",2")]
    [InlineData("var a = readOnly([0, 0, 0]); a[1] = 7; a.join()", "0,7,0")]
    [InlineData("var a = readOnly([0, 0]); [Reflect.set(a, 2, 7), a.length, a[2]].join()", "false,2,")]
    [InlineData("var a = readOnly([0, 0]); [Reflect.set(a, 1, 7), a.join('|')].join()", "true,0|7")]
    [InlineData("var a = readOnly([0, 0]); [Reflect.set(Object.create(a), 2, 7, a), a.length].join()", "false,2")]
    [InlineData("var a = readOnly([0, 0]); [Reflect.defineProperty(a, 2, { value: 1, writable: true, enumerable: true, configurable: true }), a.length].join()", "false,2")]
    [InlineData("var a = readOnly([0, 0]); a.fill(5); a.join()", "5,5")]
    [InlineData("var a = readOnly([1, 2, 3]); a.copyWithin(0, 1); a.join()", "2,3,3")]
    public void SloppyWriteFailsSilently(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute(ReadOnly);

        engine.Evaluate(script).ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("var a = readOnly([0, 0]); a[2] = 7;")]
    [InlineData("var a = readOnly([0, 0]); a[2] += 1;")]
    [InlineData("var a = readOnly([0, 0]); a[2]++;")]
    [InlineData("var a = readOnly([0, 0]); a[100000000] = 7;")]
    [InlineData("var a = readOnly([0, 0]); [a[2]] = [7];")]
    public void StrictWriteThrows(string script)
    {
        var engine = new Engine();
        engine.Execute(ReadOnly);

        var thrown = Record.Exception(() => engine.Execute("'use strict'; " + script));

        thrown.Should().BeOfType<JavaScriptException>()
            .Which.Error.AsObject().Get("name").AsString().Should().Be("TypeError");
        engine.Evaluate("[a.length, a.hasOwnProperty(2), a.hasOwnProperty(100000000)].join()").AsString().Should().Be("2,false,false");
    }

    /// <summary>
    /// <c>push</c>, <c>unshift</c> and <c>splice</c> write with <c>Set(O, P, V, true)</c>
    /// (https://tc39.es/ecma262/#sec-array.prototype.push), so the first element past the length throws,
    /// and nothing has been written when it does. With nothing to push, the final <c>Set(O, "length", len, true)</c>
    /// still throws: a non-writable data property refuses even its own value.
    /// </summary>
    [Theory]
    [InlineData("a.push()")]
    [InlineData("a.push(1)")]
    [InlineData("a.push(1, 2)")]
    [InlineData("a.unshift(1)")]
    [InlineData("a.splice(2, 0, 5)")]
    public void ThrowingBuiltInsWriteNothing(string call)
    {
        var engine = new Engine();
        engine.Execute(ReadOnly);
        engine.Execute("var a = readOnly([0, 0]);");

        var thrown = Record.Exception(() => engine.Execute(call));

        thrown.Should().BeOfType<JavaScriptException>()
            .Which.Error.AsObject().Get("name").AsString().Should().Be("TypeError");
        engine.Evaluate("[a.length, a.join('|'), a.hasOwnProperty(2), a.hasOwnProperty(3)].join()").AsString().Should().Be("2,0|0,false,false");
    }

    /// <summary>
    /// A result array the species constructor or <c>this</c> supplies is written with
    /// <c>CreateDataPropertyOrThrow</c> or <c>Set(…, true)</c>, so a non-writable length on it is a TypeError
    /// rather than an element stored past the length.
    /// </summary>
    [Theory]
    [InlineData("readOnlySpecies([1, 2]).map(x => x)")]
    [InlineData("readOnlySpecies([1, 2]).filter(x => true)")]
    [InlineData("readOnlySpecies([1, 2]).slice()")]
    [InlineData("readOnlySpecies([1, 2]).splice(0, 2)")]
    [InlineData("readOnlySpecies([1, 2]).concat([3])")]
    [InlineData("readOnlySpecies([[1], [2]]).flat()")]
    [InlineData("readOnlySpecies([1, 2]).flatMap(x => x)")]
    [InlineData("Array.from.call(function () { return readOnly([]); }, [1, 2])")]
    [InlineData("Array.from.call(function () { return readOnly([]); }, { length: 2, 0: 1, 1: 2 })")]
    [InlineData("Array.of.call(function () { return readOnly([]); }, 1, 2)")]
    public void ResultArrayWithReadOnlyLengthThrows(string script)
    {
        var engine = new Engine();
        engine.Execute(ReadOnly);

        var thrown = Record.Exception(() => engine.Evaluate(script));

        thrown.Should().BeOfType<JavaScriptException>()
            .Which.Error.AsObject().Get("name").AsString().Should().Be("TypeError");
    }
}
