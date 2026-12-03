#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// GetArrayBufferMaxByteLengthOption returns empty only when options is not an Object, and otherwise does
/// Get(options, "maxByteLength") (https://tc39.es/ecma262/#sec-getarraybuffermaxbytelengthoption). A Proxy, a function
/// and an array are Objects like any other, so each is read. Expected values are Node's.
/// </summary>
public class ArrayBufferOptionsObjectTests
{
    [Fact]
    public void AProxyOptionsBagIsReadThroughItsGetTrap()
    {
        var engine = new Engine();
        engine.Evaluate("""
            var log = [];
            var opts = new Proxy({ maxByteLength: 64 }, {
              get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); }
            });
            var ab = new ArrayBuffer(8, opts);
            var abLog = JSON.stringify(log);
            log = [];
            var sab = new SharedArrayBuffer(8, opts);
            """);

        engine.Evaluate("abLog").AsString().Should().Be("[\"get maxByteLength\"]");
        engine.Evaluate("ab.resizable").AsBoolean().Should().BeTrue();
        engine.Evaluate("ab.maxByteLength").AsNumber().Should().Be(64);
        engine.Evaluate("JSON.stringify(log)").AsString().Should().Be("[\"get maxByteLength\"]");
        engine.Evaluate("sab.growable").AsBoolean().Should().BeTrue();
        engine.Evaluate("sab.maxByteLength").AsNumber().Should().Be(64);
    }

    [Theory]
    [InlineData("new ArrayBuffer(8, new Proxy({ maxByteLength: 16 }, {})).maxByteLength", 16)]
    [InlineData("new ArrayBuffer(8, Object.assign(function () {}, { maxByteLength: 16 })).maxByteLength", 16)]
    [InlineData("new ArrayBuffer(8, Object.assign([], { maxByteLength: 16 })).maxByteLength", 16)]
    [InlineData("new SharedArrayBuffer(8, new Proxy({ maxByteLength: 16 }, {})).maxByteLength", 16)]
    [InlineData("new SharedArrayBuffer(8, Object.assign(function () {}, { maxByteLength: 16 })).maxByteLength", 16)]
    [InlineData("new SharedArrayBuffer(8, Object.assign([], { maxByteLength: 16 })).maxByteLength", 16)]
    public void AnyObjectCarriesTheOption(string expression, int expected)
    {
        new Engine().Evaluate(expression).AsNumber().Should().Be(expected);
    }

    [Theory]
    [InlineData("new ArrayBuffer(8, new Proxy({ maxByteLength: 4 }, {}))")]
    [InlineData("new SharedArrayBuffer(8, new Proxy({ maxByteLength: 4 }, {}))")]
    public void AProxyOptionsBagIsValidatedLikeAnyOther(string expression)
    {
        // byteLength 8 > maxByteLength 4 is a RangeError, which it can only be once the option is read
        new Engine().Evaluate($"try {{ {expression}; 'no error' }} catch (e) {{ e.constructor.name }}")
            .AsString().Should().Be("RangeError");
    }
}
