#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins what a prototype change does to a hidden class: nothing. The object keeps its shape, so two objects with one
/// shape can have different prototypes, and a cache keyed by the shape has to check the prototype itself when its
/// answer depends on it. https://tc39.es/ecma262/#sec-ordinarysetprototypeof
/// </summary>
public class PrototypeChangeShapeTests
{
    [TestCase("Object.setPrototypeOf(o, { x: 1 })")]
    [TestCase("Object.setPrototypeOf(o, null)")]
    [TestCase("Reflect.setPrototypeOf(o, [])")]
    [TestCase("o.__proto__ = { x: 1 }")]
    public void AnObjectKeepsItsShapeWhenItsPrototypeChanges(string change)
    {
        var engine = new Engine();
        engine.Execute("function make() { return { a: 1, b: 2 }; } var o = make(), twin = make();");
        var changed = (JsObject) engine.GetValue("o");
        var twin = (JsObject) engine.GetValue("twin");
        var shape = changed.ShapeOfOrNull;
        shape.Should().NotBeNull();

        engine.Execute(change);

        changed.Prototype.Should().NotBeSameAs(twin.Prototype);
        changed.ShapeOfOrNull.Should().BeSameAs(shape);
        twin.ShapeOfOrNull.Should().BeSameAs(shape);
    }

    /// <summary>
    /// The site has added <c>x</c> to objects of this shape before, so it knows the shape that follows.
    /// </summary>
    [TestCase("Object.defineProperty({}, 'x', { set(v) { seen.push(v); } })", "42:false")]
    [TestCase("Object.create(Object.defineProperty({}, 'x', { set(v) { seen.push(v); } }))", "42:false")]
    [TestCase("Object.defineProperty({}, 'x', { get() { return 1; } })", ":false")]
    [TestCase("Object.defineProperty({}, 'x', { value: 1 })", ":false")]
    [TestCase("Object.freeze({ x: 1 })", ":false")]
    [TestCase("new Proxy({}, { set(t, k, v) { seen.push(k + v); return true; } })", "x42:false")]
    [TestCase("{ x: 1 }", ":true")]
    [TestCase("null", ":true")]
    public void AWarmedAddAsksTheNewPrototype(string prototype, string expected)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function F() { this.a = 1; }
            function add(o, v) { o.x = v; }
            for (var i = 0; i < 40; i++) add(new F(), i);
            var seen = [], o = new F(), twin = new F();
            Object.setPrototypeOf(o, {{(prototype.StartsWith('{') ? $"({prototype})" : prototype)}});
            """);
        ((JsObject) engine.GetValue("o")).ShapeOfOrNull.Should().NotBeNull()
            .And.BeSameAs(((JsObject) engine.GetValue("twin")).ShapeOfOrNull);

        engine.Evaluate("add(o, 42); seen.join() + ':' + Object.hasOwn(o, 'x')").AsString().Should().Be(expected);

        // The object that kept its prototype still takes the property, at the same site.
        engine.Evaluate("add(twin, 7); twin.x + ':' + Object.hasOwn(twin, 'x')").AsString().Should().Be("7:true");
    }

    [TestCase("Object.defineProperty({}, 'x', { get() { return 'getter'; } })", "getter")]
    [TestCase("({ x: 'data' })", "data")]
    [TestCase("Object.create({ x: 'deep' })", "deep")]
    [TestCase("null", "undefined")]
    [TestCase("new Proxy({}, { get(t, k) { return 'trap ' + k; } })", "trap x")]
    public void AWarmedInheritedReadAsksTheNewPrototype(string prototype, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            var p = { x: 'old' };
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, p); return o; }
            function read(o) { return String(o.x); }
            function call(o) { return String(o.x?.toString()); }
            var o = make(), twin = make();
            for (var i = 0; i < 40; i++) { read(o); call(o); }
            """);

        engine.Execute($"Object.setPrototypeOf(o, {prototype})");

        engine.Evaluate("read(o) + '|' + call(o)").AsString().Should().Be($"{expected}|{expected}");
        engine.Evaluate("read(twin) + '|' + call(twin)").AsString().Should().Be("old|old");
    }

    [Test]
    public void OwnPropertiesAndEnumerationFollowTheObjectAndNotItsShape()
    {
        var engine = new Engine();
        engine.Execute("""
            function make() { return { a: 1, b: 2 }; }
            function names(o) { var r = []; for (var k in o) r.push(k); return r.join(); }
            function write(o, v) { o.a = v; o.b += v; return o.a + ',' + o.b; }
            var o = make(), twin = make(), seen = [];
            for (var i = 0; i < 40; i++) { names(make()); write(make(), i); }
            Object.setPrototypeOf(o, { set a(v) { seen.push(v); }, get b() { return -1; }, c: 3 });
            """);

        engine.Evaluate("names(o)").AsString().Should().Be("a,b,c");
        engine.Evaluate("names(twin)").AsString().Should().Be("a,b");
        engine.Evaluate("write(o, 5) + ':' + seen.length").AsString().Should().Be("5,7:0");
        engine.Evaluate("JSON.stringify(o)").AsString().Should().Be("""{"a":5,"b":7}""");
    }

    /// <summary>
    /// A spread takes the shape of its source over when both have the same prototype now, also when the shape grew under
    /// another one.
    /// </summary>
    [Test]
    public void ASpreadCopiesAnObjectWhoseShapeGrewUnderAnotherPrototype()
    {
        var engine = new Engine();
        engine.Execute("""
            var seen = [];
            function F(v) { this.a = v; }
            Object.defineProperty(F.prototype, 'x', { set(v) { seen.push(v); } });
            function copy(o) { var c = { ...o }; c.x = 1; return c; }
            for (var i = 0; i < 40; i++) copy(new F(i));
            var o = new F(1);
            Object.setPrototypeOf(o, Object.prototype);
            var c = copy(o);
            """);

        engine.Evaluate("Object.keys(c).join() + ':' + seen.length").AsString().Should().Be("a,x:0");
        engine.Evaluate("Object.getPrototypeOf(c) === Object.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("o.x = 1; Object.keys(o).join()").AsString().Should().Be("a,x");
        engine.Evaluate("var f = new F(1); f.x = 9; Object.keys(f).join() + ':' + seen.join()").AsString().Should().Be("a:9");
    }
}
