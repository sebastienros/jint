#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// An array's index keys come out in ascending numeric order whatever order they were stored in
/// (https://tc39.es/ecma262/#sec-ordinaryownpropertykeys step 2, which the array exotic object inherits).
/// Sparse storage is a dictionary, which hands keys back in insertion order, or in no order at all once a
/// removal has freed a slot, so every route over it has to sort. Expected values are Node's.
/// </summary>
public class ArraySparseKeyOrderTests
{
    // [1, , 3] with the hole filled through defineProperty: the define is what moves the array to sparse
    // storage, and index 1 is then stored after 0 and 2.
    private const string FilledHole = """
        function filled() {
          var a = [1, , 3];
          Object.defineProperty(a, 1, { value: 2, writable: true, enumerable: true, configurable: true });
          return a;
        }
        """;

    // Indices far enough apart that the array is sparse from the first write, stored in descending order.
    private const string FarApart = """
        function farApart() {
          var a = [];
          a[100000000] = 'x';
          a[5] = 'y';
          a[70] = 'z';
          return a;
        }
        """;

    [Theory]
    [InlineData("Object.keys(filled()).join()", "0,1,2")]
    [InlineData("Reflect.ownKeys(filled()).join()", "0,1,2,length")]
    [InlineData("Object.getOwnPropertyNames(filled()).join()", "0,1,2,length")]
    [InlineData("Object.values(filled()).join()", "1,2,3")]
    [InlineData("JSON.stringify(Object.entries(filled()))", "[[\"0\",1],[\"1\",2],[\"2\",3]]")]
    [InlineData("var r = []; for (var k in filled()) r.push(k); r.join()", "0,1,2")]
    [InlineData("Object.keys(Object.assign({}, filled())).join()", "0,1,2")]
    [InlineData("var r = []; Object.assign(new Proxy({}, { set(o, k, v) { r.push(k); o[k] = v; return true; } }), filled()); r.join()", "0,1,2")]
    [InlineData("JSON.stringify({ ...filled() })", "{\"0\":1,\"1\":2,\"2\":3}")]
    [InlineData("Object.keys(Object.getOwnPropertyDescriptors(filled())).join()", "0,1,2,length")]
    [InlineData("Object.keys(Object.freeze(filled())).join()", "0,1,2")]
    [InlineData("var a = filled(); a.foo = 1; a[100000000] = 9; Reflect.ownKeys(a).join()", "0,1,2,100000000,length,foo")]
    [InlineData("Object.keys(farApart()).join()", "5,70,100000000")]
    [InlineData("var r = []; for (var k in farApart()) r.push(k); r.join()", "5,70,100000000")]
    [InlineData("var r = []; for (var k in Object.create(farApart())) r.push(k); r.join()", "5,70,100000000")]
    public void IndexKeysAreAscending(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(FilledHole);
        engine.Execute(FarApart);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    /// <summary>
    /// A removal frees a dictionary slot that the next insertion reuses, so the stored order is neither
    /// insertion order nor ascending.
    /// </summary>
    [Fact]
    public void IndexKeysAreAscendingAfterARemovalReusesAStorageSlot()
    {
        var engine = new Engine();
        var keys = engine.Evaluate("""
            var a = [];
            a[100000000] = 1;
            a[10] = 2;
            a[3] = 3;
            delete a[10];
            a[7] = 4;
            Reflect.ownKeys(a).join();
            """).AsString();

        keys.Should().Be("3,7,100000000,length");
    }

    /// <summary>
    /// The host-facing enumerations of a <see cref="JsArray"/> walk the same storage, and a host reading the
    /// values of an array expects them in index order.
    /// </summary>
    [Fact]
    public void HostEnumerationOfASparseArrayIsInIndexOrder()
    {
        var engine = new Engine();
        var array = (JsArray) engine.Evaluate("""
            var a = [];
            a[100000000] = 'x';
            a[5] = 'y';
            a[70] = 'z';
            a;
            """);

        array.Select(value => value.AsString()).Should().Equal("y", "z", "x");
        array.GetEntries().Select(entry => entry.Key).Should().Equal("5", "70", "100000000");
    }
}
