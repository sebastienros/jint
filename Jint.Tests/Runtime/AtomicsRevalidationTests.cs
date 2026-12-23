#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma262/#sec-revalidateatomicaccess — an <c>Atomics</c> access is validated again after its last
/// argument is coerced, because the coercion can shrink or detach the buffer. test262 shrinks it from the index; these
/// do it from the arguments coerced after the index, where the engine used to write outside the buffer and raise a CLR
/// <see cref="IndexOutOfRangeException"/>.
/// </summary>
public class AtomicsRevalidationTests
{
    [Theory]
    [InlineData("Atomics.add(view, 3, evil)")]
    [InlineData("Atomics.and(view, 3, evil)")]
    [InlineData("Atomics.compareExchange(view, 3, evil, 0)")]
    [InlineData("Atomics.compareExchange(view, 3, 0, evil)")]
    [InlineData("Atomics.exchange(view, 3, evil)")]
    [InlineData("Atomics.or(view, 3, evil)")]
    [InlineData("Atomics.store(view, 3, evil)")]
    [InlineData("Atomics.sub(view, 3, evil)")]
    [InlineData("Atomics.xor(view, 3, evil)")]
    public void AnAccessAValueCoercionInvalidatesIsRefused(string call)
    {
        // A length-tracking view stays in bounds with fewer elements, a fixed-length one goes out of bounds, and so does
        // any view of a detached buffer.
        Outcome(call, "new Int32Array(buffer)", "buffer.resize(8)").Should().Be("RangeError");
        Outcome(call, "new Int32Array(buffer)", "buffer.resize(15)").Should().Be("RangeError");
        Outcome(call, "new Int32Array(buffer, 0, 4)", "buffer.resize(8)").Should().Be("TypeError");
        Outcome(call, "new Int32Array(buffer)", "buffer.transfer()").Should().Be("TypeError");
        Outcome(call, "new Int32Array(buffer)", "buffer.resize(16)").Should().Be("0");
    }

    private static string Outcome(string call, string view, string sideEffect)
    {
        var engine = new Engine();
        return engine.Evaluate($$"""
            (() => {
                const buffer = new ArrayBuffer(16, { maxByteLength: 16 });
                const view = {{view}};
                const evil = { valueOf() { {{sideEffect}}; return 0; } };
                try { return String({{call}}); } catch (e) { return e.constructor.name; }
            })()
            """).AsString();
    }
}
