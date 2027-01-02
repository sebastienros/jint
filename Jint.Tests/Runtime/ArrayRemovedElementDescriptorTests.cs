#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// An array keeps the descriptors a host has asked for beside its dense values. When an element goes away its descriptor
/// goes too, so that an element created there later is writable, enumerable and configurable
/// (https://tc39.es/ecma262/#sec-createdataproperty).
/// </summary>
public class ArrayRemovedElementDescriptorTests
{
    [TestCase("[1, 2, 3]", 2, "delete a[2]; a[2] = 9")]
    [TestCase("[1, 2, 3]", 2, "a.length = 2; a.push(9)")]
    [TestCase("[1, 2, 3]", 2, "a.length = 2; a[2] = 9")]
    [TestCase("[1, 2, 3]", 2, "a.length = 100; a.length = 2; a[2] = 9")]
    [TestCase("[1, 2, 3]", 2, "a.pop(); a.push(9)")]
    [TestCase("[1, 2, 3]", 2, "a.shift(); a.push(9)")]
    [TestCase("[1, 2, 3]", 2, "a.splice(0, 1); a.push(9)")]
    // a hole moves to the index
    [TestCase("[1, 2, , 4]", 1, "a.shift(); a[1] = 9")]
    [TestCase("[1, , 3]", 2, "a.unshift(0); a[2] = 9")]
    [TestCase("[1, , 3]", 2, "a.splice(0, 0, 0); a[2] = 9")]
    public void ANewElementTakesNoAttributesOfTheOneThatWasRemoved(string array, int index, string script)
    {
        var engine = new Engine();
        var a = engine.Evaluate($"var a = {array}; a").AsObject();
        a.GetOwnProperty(index).Writable = false;

        engine.Execute(script);

        engine.Evaluate($"a[{index}]").Should().Be(9);
        engine.Evaluate($"Object.getOwnPropertyDescriptor(a, {index}).writable").Should().Be(true);
        engine.Evaluate($"Object.preventExtensions(a); a[{index}] = 10; a[{index}]").Should().Be(10);
    }

    [Test]
    public void AnElementThatStaysKeepsItsAttributes()
    {
        var engine = new Engine();
        var a = engine.Evaluate("var a = [1, 2, 3, 4]; a").AsObject();
        a.GetOwnProperty(1).Writable = false;

        engine.Execute("delete a[2]; a.pop(); a.length = 2;");

        engine.Evaluate("Object.getOwnPropertyDescriptor(a, 1).writable").Should().Be(false);
    }
}
