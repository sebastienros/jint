#nullable enable

using Jint.Native;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The one argument of the <c>Array</c> constructor, from script and from
/// <see cref="Jint.Native.Array.ArrayConstructor.Construct(JsValue[])"/>. One that is no number is element 0
/// (https://tc39.es/ecma262/#sec-array), but a collection of the host is copied.
/// </summary>
public class HostArrayConstructionTests
{
    private sealed class HostObject;

    private static Engine CreateEngine()
    {
        var engine = new Engine();
        engine.SetValue("list", new List<int> { 6, 7 });
        engine.SetValue("host", new HostObject());
        engine.Execute("class Sub extends Array { }");
        return engine;
    }

    [Test]
    public void AnArrayIsTheOneElement(
        [Values("new Array(value)", "Array(value)", "new Sub(value)", "Reflect.construct(Array, [value], Sub)")] string construct,
        [Values("[6]", "[]", "[6, 7]", "new Sub(3)", "'6'", "({ })", "new Number(6)", "new Proxy([6], {})", "host")] string value)
    {
        var constructor = construct.Contains("Sub") ? "Sub" : "Array";
        CreateEngine().Evaluate($"""
            const value = {value};
            const result = {construct};
            [result.length, result[0] === value, Object.getPrototypeOf(result) === {constructor}.prototype].join()
            """).AsString().Should().Be("1,true,true");
    }

    [TestCase("new Array(list)", "false")]
    [TestCase("Array(list)", "false")]
    [TestCase("new Sub(list)", "true")]
    [TestCase("Reflect.construct(Array, [list], Sub)", "true")]
    [TestCase("Array.from(list)", "false")]
    [TestCase("Sub.from(list)", "true")]
    public void ACollectionOfTheHostIsCopied(string construct, string isSub)
    {
        CreateEngine().Evaluate($"const result = {construct}; [result.length, result[0], result[1], result instanceof Sub].join()")
            .AsString().Should().Be($"2,6,7,{isSub}");
    }

    /// <summary>
    /// By default a .NET array reaches script as an ordinary array, so it is the one element. What reaches script as a
    /// wrapper around the .NET object is copied.
    /// </summary>
    [TestCase(ArrayConversionMode.Copy, "new Array(array)", "1,true")]
    [TestCase(ArrayConversionMode.Copy, "new Array(list)", "2,false")]
    [TestCase(ArrayConversionMode.Copy, "[...array]", "2,false")]
    [TestCase(ArrayConversionMode.Copy, "Array.from(array)", "2,false")]
    [TestCase(ArrayConversionMode.LiveView, "new Array(array)", "2,false")]
    [TestCase(ArrayConversionMode.LiveView, "new Array(list)", "2,false")]
    [TestCase(ArrayConversionMode.LiveView, "[...array]", "2,false")]
    [TestCase(ArrayConversionMode.LiveView, "Array.from(array)", "2,false")]
    public void AnArrayOfTheHostIsCopiedOnlyWhenItIsWrapped(ArrayConversionMode mode, string construct, string expected)
    {
        var engine = new Engine(options => options.Interop.ArrayConversion = mode);
        engine.SetValue("array", new[] { 6, 7 });
        engine.SetValue("list", new List<int> { 6, 7 });

        engine.Evaluate($"const result = {construct}; [result.length, result[0] === array].join()").AsString().Should().Be(expected);
    }

    [Test]
    public void TheHostConstructsAnArrayAroundAnArray()
    {
        var engine = CreateEngine();
        var inner = engine.Intrinsics.Array.Construct([JsString.Create("a"), JsString.Create("b")]);

        var outer = engine.Intrinsics.Array.Construct([inner]);

        outer.Length.Should().Be(1);
        outer[0].Should().BeSameAs(inner);
        new JsArray(engine, [.. inner]).Length.Should().Be(2);
    }
}
