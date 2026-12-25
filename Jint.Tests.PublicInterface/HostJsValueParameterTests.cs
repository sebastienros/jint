#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>What script can pass to a host parameter typed as a <see cref="JsValue"/> or as one kind of it.</summary>
public class HostJsValueParameterTests
{
    public sealed class WithOptional
    {
        public WithOptional(int first, JsString? second = null, ObjectInstance? third = null, JsValue? fourth = null, int fifth = 5)
            => Made = $"{first} {second?.ToString() ?? "missing"} {(third is null ? "missing" : "object")} {fourth?.ToString() ?? "missing"} {fifth}";

        public string Made { get; }
    }

    [Theory]
    // a parameter typed JsValue gets the JavaScript null, which it can hold
    [InlineData("new WithOptional(1).Made", "1 missing missing null 5")]
    [InlineData("new WithOptional(1, 'a').Made", "1 a missing null 5")]
    [InlineData("new WithOptional(1, 'a', {}).Made", "1 a object null 5")]
    [InlineData("new WithOptional(1, 'a', {}, 'b', 6).Made", "1 a object b 6")]
    [InlineData("new (class extends WithOptional { constructor() { super(2); } })().Made", "2 missing missing null 5")]
    public void AConstructorMayBeCalledWithoutItsOptionalParameters(string script, string expected)
    {
        var engine = new Engine();
        engine.SetValue("WithOptional", TypeReference.CreateTypeReference<WithOptional>(engine));

        engine.Evaluate(script).AsString().Should().Be(expected);
    }
}
