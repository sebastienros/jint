#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A host that pushes onto an array gets what <c>array.push(x)</c> gives a script
/// (https://tc39.es/ecma262/#sec-array.prototype.push).
/// </summary>
public class HostArrayPushTests
{
    /// <summary>
    /// At the greatest length the value becomes an ordinary property, and the length that is one too many is refused.
    /// The second array is one whose elements lie too far apart for a plain store.
    /// </summary>
    [TestCase("a = [1, 2];")]
    [TestCase("a = [1, 2]; a[4000000000] = 3;")]
    public void APushPastTheGreatestLengthIsARangeError(string create)
    {
        foreach (var push in new Action<JsArray>[]
                 {
                     array => array.Push(JsNumber.Create(7)),
                     array => array.Push([JsNumber.Create(7)]),
                     array => array.Engine.Evaluate("a.push(7)"),
                 })
        {
            using var engine = new Engine();
            var array = (JsArray) engine.Evaluate($"var {create} a.length = 4294967295; a");

            var exception = Caught.Exception(() => push(array));

            exception.Should().BeOfType<JavaScriptException>().Which.Error.Get("name").Should().Be("RangeError");
            array.Length.Should().Be(uint.MaxValue);
            engine.Evaluate("[a[0], a[1], a[4294967295]].join()").Should().Be("1,2,7");
        }
    }

    [Test]
    public void APushUpToTheGreatestLengthIsTaken()
    {
        using var engine = new Engine();
        var array = (JsArray) engine.Evaluate("var a = [1, 2]; a.length = 4294967294; a");

        array.Push(JsNumber.Create(7));

        array.Length.Should().Be(uint.MaxValue);
        engine.Evaluate("[a[1], a[4294967294]].join()").Should().Be("2,7");
    }
}
