#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The <c>Array.prototype</c> generics write to a typed array through its <c>[[Set]]</c>, which refuses an immutable
/// buffer before it converts the value and before it looks at the index
/// (<see href="https://tc39.es/proposal-immutable-arraybuffer/#sec-typedarray-set">TypedArray [[Set]]</see>).
/// </summary>
public class TypedArrayImmutableBufferTests
{
    private readonly Engine _engine = new();

    public TypedArrayImmutableBufferTests()
    {
        _engine.Execute("""
            var log = [];
            var value = { valueOf() { log.push('converted'); return 9; } };
            var immutable = new Uint8Array(new Uint8Array([1, 2]).buffer.transferToImmutable());
            var immutableBigInt = new BigInt64Array(new BigInt64Array([1n, 2n]).buffer.transferToImmutable());

            function attempt(write) {
                try { write(); log.push('did not throw'); } catch (e) { log.push(e.constructor.name); }
                return log.join();
            }
            """);
    }

    [TestCase("Array.prototype.fill.call(immutable, value)")]
    [TestCase("Array.prototype.fill.call(immutableBigInt, value)")]
    [TestCase("Array.prototype.push.call(immutable, value)")]
    [TestCase("Array.prototype.unshift.call(immutable, value)")]
    [TestCase("Array.prototype.splice.call(immutable, 0, 1, value)")]
    public void AGenericRefusesTheWriteBeforeItConvertsTheValue(string write)
    {
        _engine.Evaluate($"attempt(() => {write})").AsString().Should().Be("TypeError");
        _engine.Evaluate("immutable.join() + ';' + immutableBigInt.join()").AsString().Should().Be("1,2;1,2");
    }

    [TestCase("3")]
    [TestCase("2 ** 32 + 1")]
    public void AGenericRefusesAWritePastTheLastElement(string length)
    {
        _engine.Execute($"Object.defineProperty(immutable, 'length', {{ value: {length} }});");

        _engine.Evaluate("attempt(() => Array.prototype.fill.call(immutable, value, -1))").AsString().Should().Be("TypeError");
    }

    [Test]
    public void AFillOfNoElementWritesNothingAndSucceeds()
    {
        _engine.Evaluate("attempt(() => Array.prototype.fill.call(immutable, value, 1, 1))").AsString().Should().Be("did not throw");
    }
}
