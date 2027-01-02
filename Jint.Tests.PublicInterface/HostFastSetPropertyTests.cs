#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <c>FastSetProperty</c> and <c>FastSetDataProperty</c> promise that the write always lands as an own property and replaces
/// one of the same name. A function keeps some of its properties outside its property storage, and the write reaches them too.
/// </summary>
public class HostFastSetPropertyTests
{
    private const string ShowOwnProperty = """
        function show(o, k) {
            var d = Object.getOwnPropertyDescriptor(o, k);
            return o[k] + ' ' + d.value + ' ' + d.writable + d.enumerable + d.configurable + ' '
                + Reflect.ownKeys(o).filter(x => x === k).length;
        }
        """;

    [Theory]
    [InlineData("(function f(a) { })", "name")]
    [InlineData("(function f(a) { })", "length")]
    [InlineData("(function f(a) { })", "prototype")]
    [InlineData("(function f(a) { })", "arguments")]
    [InlineData("(function f(a) { })", "caller")]
    [InlineData("(a => 1)", "name")]
    [InlineData("(class A { })", "prototype")]
    [InlineData("host", "name")]
    [InlineData("host", "length")]
    [InlineData("host", "prototype")]
    [InlineData("Math.max", "name")]
    [InlineData("Array", "prototype")]
    [InlineData("Math.max.bind()", "length")]
    public void AFastSetReachesAPropertyTheFunctionKeepsElsewhere(string expression, string name)
    {
        foreach (var deleteFirst in new[] { false, true })
        {
            foreach (var define in new Action<ObjectInstance, string>[]
            {
                static (o, n) => o.FastSetDataProperty(n, "new"),
                static (o, n) => o.FastSetProperty(n, new PropertyDescriptor("new", writable: true, enumerable: true, configurable: true)),
                static (o, n) => o.FastSetProperty((JsValue) n, new PropertyDescriptor("new", writable: true, enumerable: true, configurable: true)),
            })
            {
                var engine = new Engine();
                engine.Execute(ShowOwnProperty);
                engine.SetValue("host", new ClrFunction(engine, "old", static (_, _) => JsValue.Undefined, 1));
                var target = engine.Evaluate(expression).AsObject();
                engine.SetValue("target", target);
                if (deleteFirst)
                {
                    engine.Evaluate($"delete target['{name}']");
                }

                define(target, name);

                target.Get(name).Should().Be("new");
                engine.Evaluate($"show(target, '{name}')").Should().Be("new new truetruetrue 1");
                engine.Evaluate($"delete target['{name}'] && !target.hasOwnProperty('{name}')").Should().Be(true);
            }
        }
    }

    [Fact]
    public void AWarmReadSeesAFastSetOfADeletedName()
    {
        var engine = new Engine();
        engine.Execute("function f() { } delete f.name; function read() { return f.name; } for (var i = 0; i < 10; i++) { read(); }");

        engine.GetValue("f").AsObject().FastSetDataProperty("name", "new");

        engine.Evaluate("read()").Should().Be("new");
    }

    [Fact]
    public void AFastSetNameOfATypeReferenceIsReadBack()
    {
        var engine = new Engine();
        var reference = TypeReference.CreateTypeReference(engine, typeof(HostFastSetPropertyTests));

        reference.FastSetDataProperty("name", "new");

        reference.Get("name").Should().Be("new");
        reference.Get("name").Should().Be("new");
    }
}
