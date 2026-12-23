#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <see href="https://tc39.es/ecma262/#sec-numerictorawbytes">NumericToRawBytes</see> converts a Number written to
/// an integer element with the Table 71 operation for its type — <see href="https://tc39.es/ecma262/#sec-toint8">ToInt8</see>,
/// <see href="https://tc39.es/ecma262/#sec-touint8">ToUint8</see>, <see href="https://tc39.es/ecma262/#sec-toint16">ToInt16</see>,
/// <see href="https://tc39.es/ecma262/#sec-touint16">ToUint16</see>, <see href="https://tc39.es/ecma262/#sec-toint32">ToInt32</see>
/// and <see href="https://tc39.es/ecma262/#sec-touint32">ToUint32</see> — each of which reduces the truncated value
/// modulo 2^N. Jint truncated through a CLR <c>(long)</c> cast first, which saturates at ±2^63, so any finite
/// value of that magnitude or more stored all-ones or zero instead of its wrapped bits: <c>Int32Array</c> ← 1e20
/// read back -1 where 1661992960 is required (issue #4757). Every expected value here is what Node prints.
/// </summary>
public class TypedArrayIntegerConversionTests
{
    // Values straddling every boundary that matters: beyond ±2^63 (the old saturation), between 2^53 and 2^63
    // (exactly representable, wraps without saturating), beyond 2^32, the non-finite values and fractions.
    private const string Values = "[1e20, -1e20, 2 ** 63, -(2 ** 63), 2 ** 64 + 2 ** 12, 1.5e19, 4294967296.5, -4294967297, 2 ** 53, 1e300, -1e300, Infinity, -Infinity, NaN, -0, 255.5, -1.5, 3e9]";

    private static string Evaluate(string script) => new Engine().Evaluate(script).ToString();

    [Theory]
    [InlineData("Int8Array", "0,0,0,0,0,0,0,-1,0,0,0,0,0,0,0,-1,-1,0")]
    [InlineData("Uint8Array", "0,0,0,0,0,0,0,255,0,0,0,0,0,0,0,255,255,0")]
    [InlineData("Uint8ClampedArray", "255,0,255,0,255,255,255,0,255,255,0,255,0,0,0,255,0,255")]
    [InlineData("Int16Array", "0,0,0,0,4096,0,0,-1,0,0,0,0,0,0,0,255,-1,24064")]
    [InlineData("Uint16Array", "0,0,0,0,4096,0,0,65535,0,0,0,0,0,0,0,255,65535,24064")]
    [InlineData("Int32Array", "1661992960,-1661992960,0,0,4096,-824442880,0,-1,0,0,0,0,0,0,0,255,-1,-1294967296")]
    [InlineData("Uint32Array", "1661992960,2632974336,0,0,4096,3470524416,0,4294967295,0,0,0,0,0,0,0,255,4294967295,3000000000")]
    public void ElementWriteWrapsModuloTheElementWidth(string constructor, string expected)
    {
        Evaluate($$"""
            const values = {{Values}};
            const a = new {{constructor}}(values.length);
            values.forEach((v, i) => a[i] = v);
            Array.from(a).join(',');
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("Int8", "0,0,0,0,0,0,0,-1,0,0,0,0,0,0,0,-1,-1,0")]
    [InlineData("Uint8", "0,0,0,0,0,0,0,255,0,0,0,0,0,0,0,255,255,0")]
    [InlineData("Int16", "0,0,0,0,4096,0,0,-1,0,0,0,0,0,0,0,255,-1,24064")]
    [InlineData("Uint16", "0,0,0,0,4096,0,0,65535,0,0,0,0,0,0,0,255,65535,24064")]
    [InlineData("Int32", "1661992960,-1661992960,0,0,4096,-824442880,0,-1,0,0,0,0,0,0,0,255,-1,-1294967296")]
    [InlineData("Uint32", "1661992960,2632974336,0,0,4096,3470524416,0,4294967295,0,0,0,0,0,0,0,255,4294967295,3000000000")]
    public void DataViewSetterWrapsModuloTheElementWidth(string type, string expected)
    {
        Evaluate($$"""
            const values = {{Values}};
            const dv = new DataView(new ArrayBuffer(8));
            values.map(v => { dv.set{{type}}(0, v, true); return dv.get{{type}}(0, true); }).join(',');
            """).Should().Be(expected);
    }

    [Fact]
    public void DataViewBigEndianSetterWraps()
    {
        Evaluate("""
            const dv = new DataView(new ArrayBuffer(4));
            dv.setInt32(0, 1e20);
            dv.getInt32(0) + ',' + dv.getUint8(0);
            """).Should().Be("1661992960,99");
    }

    [Fact]
    public void IssueReproduction()
    {
        Evaluate("""
            const a = new Int32Array(1);
            a[0] = 1e20;
            const u = new Uint8Array(1);
            u[0] = 1e20;
            const dv = new DataView(new ArrayBuffer(4));
            dv.setInt32(0, 1e20, true);
            [a[0], u[0], dv.getInt32(0, true)].join(',');
            """).Should().Be("1661992960,0,1661992960");
    }

    [Theory]
    [InlineData("const u8 = new Uint8Array(4); u8.fill(1e20); u8.join(',')", "0,0,0,0")]
    [InlineData("Int16Array.from([1e20, -1e20]).join(',')", "0,0")]
    [InlineData("Int32Array.of(1e20).join(',')", "1661992960")]
    [InlineData("new Int32Array([1e20, -1e20]).join(',')", "1661992960,-1661992960")]
    [InlineData("const i32 = new Int32Array(2); i32.set(new Float64Array([1e20, -1e20])); i32.join(',')", "1661992960,-1661992960")]
    [InlineData("const i32 = new Int32Array(2); i32.set([1e20, -1e20]); i32.join(',')", "1661992960,-1661992960")]
    [InlineData("new Int32Array(new Float64Array([1e20, -1e20])).join(',')", "1661992960,-1661992960")]
    [InlineData("new Int32Array([1]).map(x => 1e20).join(',')", "1661992960")]
    [InlineData("new Int32Array([1]).with(0, 1e20).join(',')", "1661992960")]
    [InlineData("const a = new Uint32Array(1); Object.defineProperty(a, 0, { value: -1e20 }); a[0]", "2632974336")]
    [InlineData("const a = new Uint16Array(1); Reflect.set(a, 0, 2 ** 64 + 2 ** 12); a[0]", "4096")]
    public void EveryWriteLaneWraps(string script, string expected)
    {
        Evaluate(script).Should().Be(expected);
    }

    [Fact]
    public void AtomicsValueConversionWraps()
    {
        Evaluate("""
            const sab = new Int32Array(new SharedArrayBuffer(16));
            Atomics.store(sab, 0, 1e20);
            Atomics.add(sab, 1, 1e20);
            Atomics.exchange(sab, 2, -1e20);
            const u8 = new Uint8Array(new SharedArrayBuffer(2));
            Atomics.store(u8, 0, 1e20 + 2 ** 20);
            Atomics.sub(u8, 1, -1e20);
            Array.from(sab).join(',') + ';' + Array.from(u8).join(',');
            """).Should().Be("1661992960,1661992960,-1661992960,0;0,0");
    }

    // Atomics.store (https://tc39.es/ecma262/#sec-atomics.store) returns the ToIntegerOrInfinity of its value, which
    // has no negative zero.
    [Theory]
    [InlineData("-0.5", "0")]
    [InlineData("-0", "0")]
    [InlineData("-1.5", "-1")]
    public void AtomicsStoreReturnsTheConvertedValue(string value, string expected)
    {
        Evaluate($$"""
            const stored = Atomics.store(new Int32Array(1), 0, {{value}});
            Object.is(stored, -0) ? '-0' : String(stored);
            """).Should().Be(expected);
    }

    // ToUint16 (https://tc39.es/ecma262/#sec-touint16) behind String.fromCharCode, the same modulo-2^16 reduction.
    [Fact]
    public void FromCharCodeWrapsModulo2To16()
    {
        Evaluate("[-1, 1e20, -1e20, 2 ** 53 + 65, -65535.5, 65601.9, NaN, Infinity].map(c => String.fromCharCode(c).charCodeAt(0)).join(',')")
            .Should().Be("65535,0,0,64,1,65,0,0");
    }

    [Theory]
    [InlineData("new Float32Array([1e20])[0]", "100000002004087730000")]
    [InlineData("new Float64Array([1e20, -0])[0] + ',' + Object.is(new Float64Array([-0])[0], -0)", "100000000000000000000,true")]
    [InlineData("new BigInt64Array([2n ** 63n, 2n ** 64n + 5n]).join(',')", "-9223372036854775808,5")]
    [InlineData("new BigUint64Array([-1n]).join(',')", "18446744073709551615")]
    public void NonIntegerElementTypesAreUnchanged(string script, string expected)
    {
        Evaluate(script).Should().Be(expected);
    }
}
